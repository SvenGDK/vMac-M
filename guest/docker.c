// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

/*
 * vMac-M Docker: the Docker of Windows for every program in macOS.
 *
 * vMac-M's Docker bridge listens on Windows, which macOS reaches at 10.0.2.2: an address of the
 * local network. macOS's Local Network privacy lets only the programs it allowed reach that
 * network (Terminal, once it asked), so Docker's command line failed in IDEs, build tools and
 * `vmacmctl exec`. Programs reach Docker on the socket /var/run/vmac-m-docker.sock instead, the
 * host of the Docker context vmac-m: launchd listens there and starts this program as root for
 * each connection, with the connection as its input and output. Local Network privacy leaves
 * root alone: this passes the connection on to the bridge, at the port vMac-M wrote into
 * docker-port, and back, until both sides ended. Where one side ends what it sends (a command's
 * input that ended), the other side learns of it, and still sends what it has.
 *
 * Where the bridge can't be reached, Docker's command line gets an answer as from Docker itself,
 * which it shows: "Error response from daemon: ..." with what to do.
 */

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

typedef long ssize_t;
typedef unsigned int socklen_t;

struct pollfd { int fd; short events; short revents; };
struct sockaddr { uint8_t sa_len; uint8_t sa_family; char sa_data[14]; };
struct sockaddr_in {
    uint8_t sin_len;
    uint8_t sin_family;
    uint16_t sin_port;
    uint32_t sin_addr;
    char sin_zero[8];
};

#define O_RDONLY 0x0000
#define O_NONBLOCK 0x0004
#define F_GETFL 3
#define F_SETFL 4
#define POLLIN 0x0001
#define POLLOUT 0x0004
#define POLLERR 0x0008
#define POLLHUP 0x0010
#define EINTR 4
#define EAGAIN 35
#define AF_INET 2
#define SOCK_STREAM 1
#define SOL_SOCKET 0xffff
#define SO_NOSIGPIPE 0x1022
#define IPPROTO_TCP 6
#define TCP_NODELAY 0x01
#define SHUT_WR 1

int open(const char *path, int flags, ...);
int close(int fd);
ssize_t read(int fd, void *buf, size_t n);
ssize_t write(int fd, const void *buf, size_t n);
int fcntl(int fd, int cmd, ...);
int poll(struct pollfd *fds, unsigned int n, int timeout);
int socket(int domain, int type, int protocol);
int connect(int fd, const struct sockaddr *addr, socklen_t len);
int setsockopt(int fd, int level, int name, const void *value, socklen_t len);
int shutdown(int fd, int how);
int snprintf(char *buf, size_t n, const char *fmt, ...);
size_t strlen(const char *s);
void exit(int code);
extern int *__error(void);
#define errno (*__error())

#define PORT_FILE "/Library/Application Support/vMac-M/docker-port"
#define BRIDGE 0x0A000202u /* 10.0.2.2: Windows, as QEMU shows it to macOS */
#define CLIENT 0           /* launchd's connection: input and output alike */

static void WriteAll(int fd, const char *p, size_t n)
{
    while (n > 0) {
        ssize_t w = write(fd, p, n);
        if (w < 0 && errno == EINTR) {
            continue;
        }
        if (w <= 0) {
            return;
        }
        p += w;
        n -= (size_t)w;
    }
}

static void Note(const char *text)
{
    WriteAll(2, text, strlen(text));
    WriteAll(2, "\n", 1);
}

/* Answers the request with Docker's form of an error, then closes. */
static void Refuse(const char *text)
{
    char body[600], head[200], sink[16384];
    struct pollfd p = { CLIENT, POLLIN, 0 };
    int b = snprintf(body, sizeof(body), "{\"message\":\"%s\"}\n", text);
    int h = snprintf(head, sizeof(head),
                     "HTTP/1.1 503 Service Unavailable\r\nContent-Type: application/json\r\n"
                     "Content-Length: %d\r\nConnection: close\r\n\r\n", b);

    Note(text);
    /* The request first: a client still writing it is not cut off. */
    if (poll(&p, 1, 2000) > 0) {
        (void)read(CLIENT, sink, sizeof(sink));
    }
    WriteAll(CLIENT, head, (size_t)h);
    WriteAll(CLIENT, body, (size_t)b);
    shutdown(CLIENT, SHUT_WR);
    while (poll(&p, 1, 1000) > 0 && read(CLIENT, sink, sizeof(sink)) > 0) {
    }
    exit(0);
}

static int Port(void)
{
    char text[16];
    int f = open(PORT_FILE, O_RDONLY), port = 0;
    ssize_t n, i;

    if (f < 0) {
        return 0;
    }
    n = read(f, text, sizeof(text));
    close(f);
    for (i = 0; i < n && text[i] >= '0' && text[i] <= '9' && port <= 65535; i++) {
        port = port * 10 + (text[i] - '0');
    }
    return port > 0 && port <= 65535 ? port : 0;
}

/* One direction of the connection: what one side sent, until the other took it. */
struct Way {
    int from, to;
    char buf[65536];
    size_t off, len;
    bool ended; /* the sending side ended what it sends */
    bool done;  /* and the other side learned of it */
};

static void Relay(int client, int bridge)
{
    static struct Way up, down;
    struct Way *ways[2] = { &up, &down };
    int one = 1, i;

    up.from = client;
    up.to = bridge;
    down.from = bridge;
    down.to = client;
    fcntl(client, F_SETFL, fcntl(client, F_GETFL) | O_NONBLOCK);
    fcntl(bridge, F_SETFL, fcntl(bridge, F_GETFL) | O_NONBLOCK);
    setsockopt(client, SOL_SOCKET, SO_NOSIGPIPE, &one, sizeof(one));
    setsockopt(bridge, SOL_SOCKET, SO_NOSIGPIPE, &one, sizeof(one));
    setsockopt(bridge, IPPROTO_TCP, TCP_NODELAY, &one, sizeof(one));

    while (!up.done || !down.done) {
        struct pollfd p[2] = { { client, 0, 0 }, { bridge, 0, 0 } };
        for (i = 0; i < 2; i++) {
            struct Way *w = ways[i];
            short *from = w->from == client ? &p[0].events : &p[1].events;
            short *to = w->to == client ? &p[0].events : &p[1].events;
            if (!w->ended && w->len == 0) {
                *from |= POLLIN;
            }
            if (w->len > 0) {
                *to |= POLLOUT;
            }
        }
        for (i = 0; i < 2; i++) {
            if (!p[i].events) {
                p[i].fd = -1;
            }
        }
        if (poll(p, 2, -1) < 0) {
            if (errno == EINTR) {
                continue;
            }
            exit(1);
        }
        for (i = 0; i < 2; i++) {
            struct Way *w = ways[i];
            short from = w->from == client ? p[0].revents : p[1].revents;
            if (!w->ended && w->len == 0 && (from & (POLLIN | POLLHUP | POLLERR))) {
                ssize_t n = read(w->from, w->buf, sizeof(w->buf));
                if (n > 0) {
                    w->off = 0;
                    w->len = (size_t)n;
                } else if (n == 0) {
                    w->ended = true;
                } else if (errno != EAGAIN && errno != EINTR) {
                    exit(1); /* a side broke off: the other side's connection ends with this */
                }
            }
            /* What was just read goes on at once, where the other side takes it now. */
            if (w->len > 0) {
                ssize_t n = write(w->to, w->buf + w->off, w->len);
                if (n > 0) {
                    w->off += (size_t)n;
                    w->len -= (size_t)n;
                } else if (n < 0 && errno != EAGAIN && errno != EINTR) {
                    exit(1);
                }
            }
            if (w->ended && w->len == 0 && !w->done) {
                shutdown(w->to, SHUT_WR);
                w->done = true;
            }
        }
    }
}

int main(void)
{
    struct sockaddr_in a = { 0 };
    int port = Port(), s;

    if (!port) {
        Refuse("vMac-M does not share Docker with this VM now. On Windows, turn Docker on in the VM's "
               "Settings > Sharing, and keep vMac-M running.");
    }
    s = socket(AF_INET, SOCK_STREAM, 0);
    a.sin_len = sizeof(a);
    a.sin_family = AF_INET;
    a.sin_port = __builtin_bswap16((uint16_t)port);
    a.sin_addr = __builtin_bswap32(BRIDGE);
    if (s < 0 || connect(s, (const struct sockaddr *)&a, sizeof(a)) < 0) {
        Refuse("vMac-M's Docker bridge does not answer on Windows. Start vMac-M there, or restart the VM.");
    }
    Relay(CLIENT, s);
    return 0;
}
