// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

/*
 * vmac-xcode: vMac-M's build and debug service in macOS, for Visual Studio and `vmacmctl xcode`.
 *
 * It runs as root (a LaunchDaemon) and listens on TCP port 7311, which vMac-M forwards to from
 * 127.0.0.1 on Windows through QEMU. Each connection runs one program:
 *
 *   1. The client sends one line of JSON: {"token": ..., "argv": [...], "cwd": ..., "env": {...},
 *      "user": ...}. The token is the one in /var/db/vmac-m/xcode.token, which only root reads; on
 *      Windows, vMac-M reads it through macOS's guest agent.
 *   2. vmac-xcode answers with one line of JSON: {"ok": true, "pid": ..., "user": ..., "uid": ...,
 *      "home": ..., "version": ...}, or {"ok": false, "error": ...}.
 *   3. Frames follow in both directions: a type byte, a 32-bit little-endian length, and the
 *      payload. The client sends its input (1), the end of its input (2) and signals (3); vmac-xcode
 *      sends the program's output (0x11), its errors (0x12) and, last, its end (0x13: the exit code,
 *      or minus the signal that ended it).
 *
 * The program runs as the user the request names, else the user at the screen, else the first
 * user macOS made: in that user's session (launchctl asuser), so it can open windows and reach the
 * Simulator, and in a process group of its own. When the connection ends before the program, the
 * program and everything it started in its group end too.
 *
 * vMac-M starts the service through macOS's own guest agent, not launchd: macOS lets the programs
 * that agent starts, and theirs, read the folders Windows shares, which it refuses programs a
 * LaunchDaemon starts.
 *
 * Usage: vmac-xcode serve [PORT] [--log FILE]
 *                                    the service; its messages go to FILE
 *        vmac-xcode run-as UID DIR PROGRAM [ARGUMENT...]
 *                                    the step that becomes the user and runs the program
 *        vmac-xcode --version
 */

#include <stdarg.h>
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifndef VMAC_VERSION
#define VMAC_VERSION "dev"
#endif

/* ------------------------------------------------------------------ libSystem */

typedef long ssize_t;
typedef int pid_t;
typedef unsigned int uid_t;
typedef unsigned int gid_t;
typedef unsigned short mode_t;
typedef unsigned int socklen_t;
typedef long time_t;

struct timespec { time_t tv_sec; long tv_nsec; };
struct pollfd { int fd; short events; short revents; };
struct sockaddr_in {
    uint8_t sin_len;
    uint8_t sin_family;
    uint16_t sin_port;
    uint32_t sin_addr;
    char sin_zero[8];
};
struct sockaddr { uint8_t sa_len; uint8_t sa_family; char sa_data[14]; };
struct passwd {
    char *pw_name;
    char *pw_passwd;
    uid_t pw_uid;
    gid_t pw_gid;
    time_t pw_change;
    char *pw_class;
    char *pw_gecos;
    char *pw_dir;
    char *pw_shell;
    time_t pw_expire;
};
struct stat {
    int32_t st_dev;
    uint16_t st_mode;
    uint16_t st_nlink;
    uint64_t st_ino;
    uint32_t st_uid;
    uint32_t st_gid;
    int32_t st_rdev;
    struct timespec st_atimespec, st_mtimespec, st_ctimespec, st_birthtimespec;
    int64_t st_size;
    int64_t st_blocks;
    int32_t st_blksize;
    uint32_t st_flags;
    uint32_t st_gen;
    int32_t st_lspare;
    int64_t st_qspare[2];
};
struct tm {
    int tm_sec, tm_min, tm_hour, tm_mday, tm_mon, tm_year, tm_wday, tm_yday, tm_isdst;
    long tm_gmtoff;
    char *tm_zone;
};

#define O_RDONLY 0x0000
#define O_WRONLY 0x0001
#define O_RDWR 0x0002
#define O_NONBLOCK 0x0004
#define O_APPEND 0x0008
#define O_CREAT 0x0200
#define O_TRUNC 0x0400
#define O_CLOEXEC 0x1000000
#define F_SETFD 2
#define F_GETFL 3
#define F_SETFL 4
#define FD_CLOEXEC 1
#define POLLIN 0x0001
#define POLLOUT 0x0004
#define POLLERR 0x0008
#define POLLHUP 0x0010
#define EINTR 4
#define ECHILD 10
#define EAGAIN 35
#define AF_INET 2
#define SOCK_STREAM 1
#define IPPROTO_TCP 6
#define SOL_SOCKET 0xffff
#define SO_REUSEADDR 0x0004
#define SO_KEEPALIVE 0x0008
#define SO_NOSIGPIPE 0x1022
#define TCP_NODELAY 0x01
#define SHUT_WR 1
#define SIGKILL 9
#define SIGPIPE 13
#define SIGTERM 15
#define SIGCHLD 20
#define SIG_DFL ((void (*)(int))0)
#define SIG_IGN ((void (*)(int))1)
#define WNOHANG 1
#define CLOCK_MONOTONIC 6
#define _CS_DARWIN_USER_TEMP_DIR 65537

extern int *__error(void);
#define errno (*__error())

int open(const char *path, int flags, ...);
int close(int fd);
ssize_t read(int fd, void *buf, size_t n);
ssize_t write(int fd, const void *buf, size_t n);
int fcntl(int fd, int cmd, ...);
int poll(struct pollfd *fds, unsigned int n, int timeout);
int pipe(int fds[2]);
int dup2(int from, int to);
int mkdir(const char *path, mode_t mode);
int chmod(const char *path, mode_t mode);
int chdir(const char *path);
int rename(const char *from, const char *to);
int stat(const char *path, struct stat *st);
pid_t fork(void);
pid_t setsid(void);
int execve(const char *path, char *const argv[], char *const envp[]);
int execvp(const char *file, char *const argv[]);
void _exit(int status) __attribute__((noreturn));
pid_t waitpid(pid_t pid, int *status, int options);
int kill(pid_t pid, int sig);
int killpg(pid_t pgrp, int sig);
pid_t getpid(void);
uid_t getuid(void);
uid_t geteuid(void);
int setuid(uid_t uid);
int setgid(gid_t gid);
int initgroups(const char *name, int basegid);
struct passwd *getpwuid(uid_t uid);
struct passwd *getpwnam(const char *name);
int socket(int domain, int type, int protocol);
int setsockopt(int fd, int level, int name, const void *value, socklen_t len);
int bind(int fd, const struct sockaddr *addr, socklen_t len);
int listen(int fd, int backlog);
int accept(int fd, struct sockaddr *addr, socklen_t *len);
int shutdown(int fd, int how);
void arc4random_buf(void *buf, size_t n);
size_t confstr(int name, char *buf, size_t len);
int setenv(const char *name, const char *value, int overwrite);
void *malloc(size_t n);
void *calloc(size_t count, size_t n);
void *realloc(void *p, size_t n);
void free(void *p);
void *memcpy(void *dst, const void *src, size_t n);
void *memmove(void *dst, const void *src, size_t n);
void *memset(void *p, int c, size_t n);
size_t strlen(const char *s);
int strcmp(const char *a, const char *b);
int strncmp(const char *a, const char *b, size_t n);
char *strdup(const char *s);
char *strerror(int e);
int snprintf(char *buf, size_t n, const char *fmt, ...);
int vsnprintf(char *buf, size_t n, const char *fmt, va_list ap);
long strtol(const char *s, char **end, int base);
unsigned int sleep(unsigned int seconds);
int usleep(unsigned int us);
time_t time(time_t *t);
struct tm *localtime_r(const time_t *t, struct tm *out);
size_t strftime(char *buf, size_t n, const char *fmt, const struct tm *tm);
void (*signal(int sig, void (*handler)(int)))(int);
int clock_gettime(int clock, struct timespec *ts);

/* ------------------------------------------------------------------ common */

#define DEFAULT_PORT 7311
#define DEFAULT_SELF "/Library/Application Support/vMac-M/vmac-xcode"
#define TOKEN_DIR "/var/db/vmac-m"
#define TOKEN_FILE TOKEN_DIR "/xcode.token"
#define REQUEST_MAX (1024 * 1024)
#define FRAME_MAX (4 * 1024 * 1024)
#define OUT_HIGH (16 * 1024 * 1024) /* above this much unsent output, the pipes wait */
#define MAX_ENV 512

enum {
    IN_DATA = 1, IN_EOF = 2, IN_SIGNAL = 3, IN_NOOP = 4,
    OUT_STDOUT = 0x11, OUT_STDERR = 0x12, OUT_EXIT = 0x13,
};

static char self_path[1024] = DEFAULT_SELF;

static void say(const char *fmt, ...)
{
    char line[2048];
    char stamp[32];
    time_t now = time(0);
    struct tm tm;
    va_list ap;
    int n;

    localtime_r(&now, &tm);
    strftime(stamp, sizeof(stamp), "%Y-%m-%d %H:%M:%S", &tm);
    n = snprintf(line, sizeof(line), "%s [%d] ", stamp, (int)getpid());
    va_start(ap, fmt);
    vsnprintf(line + n, sizeof(line) - (size_t)n - 1, fmt, ap);
    va_end(ap);
    n = (int)strlen(line);
    line[n++] = '\n';
    (void)!write(2, line, (size_t)n);
}

static int64_t now_ms(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (int64_t)ts.tv_sec * 1000 + ts.tv_nsec / 1000000;
}

static void set_cloexec(int fd) { fcntl(fd, F_SETFD, FD_CLOEXEC); }

static void set_nonblock(int fd)
{
    int fl = fcntl(fd, F_GETFL);
    if (fl >= 0) {
        fcntl(fd, F_SETFL, fl | O_NONBLOCK);
    }
}

static uint16_t port_be(int port) { return (uint16_t)(((port & 0xff) << 8) | ((port >> 8) & 0xff)); }

/* Writes all of @buf to @fd, waiting where it is non-blocking and full. */
static bool write_all(int fd, const void *buf, size_t n)
{
    const char *p = buf;
    while (n > 0) {
        ssize_t w = write(fd, p, n);
        if (w < 0) {
            if (errno == EINTR) {
                continue;
            }
            if (errno == EAGAIN) {
                struct pollfd pf = { fd, POLLOUT, 0 };
                if (poll(&pf, 1, 30000) <= 0) {
                    return false;
                }
                continue;
            }
            return false;
        }
        p += w;
        n -= (size_t)w;
    }
    return true;
}

/* ------------------------------------------------------------------ growable buffers */

typedef struct Buf {
    char *data;
    size_t len, cap, off; /* the bytes from off to len are pending */
} Buf;

static bool buf_reserve(Buf *b, size_t more)
{
    if (b->off > 0 && b->off == b->len) {
        b->off = b->len = 0;
    }
    if (b->len + more <= b->cap) {
        return true;
    }
    if (b->off > 0) {
        memmove(b->data, b->data + b->off, b->len - b->off);
        b->len -= b->off;
        b->off = 0;
        if (b->len + more <= b->cap) {
            return true;
        }
    }
    size_t cap = b->cap ? b->cap : 65536;
    while (cap < b->len + more) {
        cap *= 2;
    }
    char *d = realloc(b->data, cap);
    if (!d) {
        return false;
    }
    b->data = d;
    b->cap = cap;
    return true;
}

static bool buf_add(Buf *b, const void *p, size_t n)
{
    if (!buf_reserve(b, n)) {
        return false;
    }
    if (n) {
        memcpy(b->data + b->len, p, n);
    }
    b->len += n;
    return true;
}

static size_t buf_pending(const Buf *b) { return b->len - b->off; }

static bool add_frame(Buf *b, uint8_t type, const void *p, uint32_t n)
{
    uint8_t h[5] = { type, (uint8_t)n, (uint8_t)(n >> 8), (uint8_t)(n >> 16), (uint8_t)(n >> 24) };
    return buf_add(b, h, 5) && buf_add(b, p, n);
}

/* ------------------------------------------------------------------ JSON */

/* The request, as its first line carries it. */
typedef struct Request {
    char *token;
    char *cwd;
    char *user;
    char **argv;  /* NULL-terminated */
    int argc;
    char **env;   /* "NAME=value", NULL-terminated */
    int envc;
} Request;

typedef struct Parser {
    const char *p, *end;
    const char *error;
} Parser;

static void skip_ws(Parser *ps)
{
    while (ps->p < ps->end && (*ps->p == ' ' || *ps->p == '\t' || *ps->p == '\r' || *ps->p == '\n')) {
        ps->p++;
    }
}

static int hexval(char c)
{
    if (c >= '0' && c <= '9') {
        return c - '0';
    }
    if (c >= 'a' && c <= 'f') {
        return c - 'a' + 10;
    }
    if (c >= 'A' && c <= 'F') {
        return c - 'A' + 10;
    }
    return -1;
}

static bool put_utf8(Buf *b, uint32_t cp)
{
    char u[4];
    size_t n;
    if (cp < 0x80) {
        u[0] = (char)cp;
        n = 1;
    } else if (cp < 0x800) {
        u[0] = (char)(0xC0 | (cp >> 6));
        u[1] = (char)(0x80 | (cp & 0x3F));
        n = 2;
    } else if (cp < 0x10000) {
        u[0] = (char)(0xE0 | (cp >> 12));
        u[1] = (char)(0x80 | ((cp >> 6) & 0x3F));
        u[2] = (char)(0x80 | (cp & 0x3F));
        n = 3;
    } else {
        u[0] = (char)(0xF0 | (cp >> 18));
        u[1] = (char)(0x80 | ((cp >> 12) & 0x3F));
        u[2] = (char)(0x80 | ((cp >> 6) & 0x3F));
        u[3] = (char)(0x80 | (cp & 0x3F));
        n = 4;
    }
    return buf_add(b, u, n);
}

static bool read_hex4(Parser *ps, uint32_t *out)
{
    uint32_t v = 0;
    for (int i = 0; i < 4; i++) {
        int h = ps->p < ps->end ? hexval(*ps->p) : -1;
        if (h < 0) {
            ps->error = "a bad \\u escape";
            return false;
        }
        v = v * 16 + (uint32_t)h;
        ps->p++;
    }
    *out = v;
    return true;
}

/* A string, as a new NUL-terminated copy; NULL with ps->error set where it is no valid string. */
static char *parse_string(Parser *ps)
{
    Buf b = { 0 };
    skip_ws(ps);
    if (ps->p >= ps->end || *ps->p != '"') {
        ps->error = "a string was expected";
        return 0;
    }
    ps->p++;
    while (ps->p < ps->end && *ps->p != '"') {
        char c = *ps->p++;
        if ((unsigned char)c < 0x20) {
            ps->error = "a control character in a string";
            goto fail;
        }
        if (c != '\\') {
            if (!buf_add(&b, &c, 1)) {
                goto nomem;
            }
            continue;
        }
        if (ps->p >= ps->end) {
            break;
        }
        c = *ps->p++;
        char e;
        switch (c) {
        case '"': e = '"'; break;
        case '\\': e = '\\'; break;
        case '/': e = '/'; break;
        case 'b': e = '\b'; break;
        case 'f': e = '\f'; break;
        case 'n': e = '\n'; break;
        case 'r': e = '\r'; break;
        case 't': e = '\t'; break;
        case 'u': {
            uint32_t cp, lo;
            if (!read_hex4(ps, &cp)) {
                goto fail;
            }
            if (cp >= 0xD800 && cp < 0xDC00) {
                if (ps->end - ps->p < 6 || ps->p[0] != '\\' || ps->p[1] != 'u') {
                    ps->error = "a lone surrogate";
                    goto fail;
                }
                ps->p += 2;
                if (!read_hex4(ps, &lo) || lo < 0xDC00 || lo >= 0xE000) {
                    ps->error = "a lone surrogate";
                    goto fail;
                }
                cp = 0x10000 + ((cp - 0xD800) << 10) + (lo - 0xDC00);
            } else if (cp >= 0xDC00 && cp < 0xE000) {
                ps->error = "a lone surrogate";
                goto fail;
            }
            if (cp == 0) {
                ps->error = "a NUL character in a string";
                goto fail;
            }
            if (!put_utf8(&b, cp)) {
                goto nomem;
            }
            continue;
        }
        default:
            ps->error = "a bad escape";
            goto fail;
        }
        if (!buf_add(&b, &e, 1)) {
            goto nomem;
        }
    }
    if (ps->p >= ps->end) {
        ps->error = "an unterminated string";
        goto fail;
    }
    ps->p++;
    if (!buf_add(&b, "", 1)) {
        goto nomem;
    }
    return b.data;
nomem:
    ps->error = "out of memory";
fail:
    free(b.data);
    return 0;
}

/* Skips a value of any kind: a request may carry fields this version does not know. */
static bool skip_value(Parser *ps, int depth)
{
    skip_ws(ps);
    if (ps->p >= ps->end || depth > 32) {
        ps->error = "a value was expected";
        return false;
    }
    char c = *ps->p;
    if (c == '"') {
        char *s = parse_string(ps);
        free(s);
        return s != 0;
    }
    if (c == '{' || c == '[') {
        char close_c = c == '{' ? '}' : ']';
        ps->p++;
        skip_ws(ps);
        if (ps->p < ps->end && *ps->p == close_c) {
            ps->p++;
            return true;
        }
        while (1) {
            if (c == '{') {
                char *k = parse_string(ps);
                if (!k) {
                    return false;
                }
                free(k);
                skip_ws(ps);
                if (ps->p >= ps->end || *ps->p != ':') {
                    ps->error = "':' was expected";
                    return false;
                }
                ps->p++;
            }
            if (!skip_value(ps, depth + 1)) {
                return false;
            }
            skip_ws(ps);
            if (ps->p < ps->end && *ps->p == ',') {
                ps->p++;
                continue;
            }
            if (ps->p < ps->end && *ps->p == close_c) {
                ps->p++;
                return true;
            }
            ps->error = "',' or the end was expected";
            return false;
        }
    }
    /* a number, true, false or null */
    const char *start = ps->p;
    while (ps->p < ps->end && *ps->p != ',' && *ps->p != '}' && *ps->p != ']' && *ps->p != ' ' &&
           *ps->p != '\t' && *ps->p != '\r' && *ps->p != '\n') {
        ps->p++;
    }
    if (ps->p == start) {
        ps->error = "a value was expected";
        return false;
    }
    return true;
}

static void free_list(char **a, int n)
{
    if (!a) {
        return;
    }
    for (int i = 0; i < n; i++) {
        free(a[i]);
    }
    free(a);
}

/* Appends @s to the NULL-terminated list @a of @n, which grows as it needs. */
static bool list_add(char ***a, int *n, int *cap, char *s)
{
    if (*n + 1 >= *cap) {
        int ncap = *cap ? *cap * 2 : 8;
        char **b = realloc(*a, (size_t)ncap * sizeof(char *));
        if (!b) {
            return false;
        }
        *a = b;
        *cap = ncap;
    }
    (*a)[(*n)++] = s;
    (*a)[*n] = 0;
    return true;
}

static bool parse_string_array(Parser *ps, char ***out, int *count)
{
    char **a = 0;
    int n = 0, cap = 0;
    if (!list_add(&a, &n, &cap, 0)) {
        ps->error = "out of memory";
        return false;
    }
    n = 0;
    a[0] = 0;
    skip_ws(ps);
    if (ps->p >= ps->end || *ps->p != '[') {
        ps->error = "an array was expected";
        goto fail;
    }
    ps->p++;
    skip_ws(ps);
    if (ps->p < ps->end && *ps->p == ']') {
        ps->p++;
        goto done;
    }
    while (1) {
        char *s = parse_string(ps);
        if (!s) {
            goto fail;
        }
        if (!list_add(&a, &n, &cap, s)) {
            free(s);
            ps->error = "out of memory";
            goto fail;
        }
        skip_ws(ps);
        if (ps->p < ps->end && *ps->p == ',') {
            ps->p++;
            continue;
        }
        if (ps->p < ps->end && *ps->p == ']') {
            ps->p++;
            break;
        }
        ps->error = "',' or ']' was expected";
        goto fail;
    }
done:
    *out = a;
    *count = n;
    return true;
fail:
    free_list(a, n);
    return false;
}

static bool parse_env(Parser *ps, Request *r)
{
    int cap = 0;
    if (!list_add(&r->env, &r->envc, &cap, 0)) {
        ps->error = "out of memory";
        return false;
    }
    r->envc = 0;
    r->env[0] = 0;
    skip_ws(ps);
    if (ps->p >= ps->end || *ps->p != '{') {
        ps->error = "env is no object";
        return false;
    }
    ps->p++;
    skip_ws(ps);
    if (ps->p < ps->end && *ps->p == '}') {
        ps->p++;
        return true;
    }
    while (1) {
        char *k = parse_string(ps);
        if (!k) {
            return false;
        }
        skip_ws(ps);
        if (ps->p >= ps->end || *ps->p != ':') {
            free(k);
            ps->error = "':' was expected";
            return false;
        }
        ps->p++;
        char *v = parse_string(ps);
        if (!v) {
            free(k);
            return false;
        }
        size_t kl = strlen(k), vl = strlen(v);
        bool bad = kl == 0;
        for (size_t i = 0; i < kl; i++) {
            bad |= k[i] == '=';
        }
        char *kv = bad ? 0 : malloc(kl + vl + 2);
        if (kv) {
            memcpy(kv, k, kl);
            kv[kl] = '=';
            memcpy(kv + kl + 1, v, vl + 1);
        }
        free(k);
        free(v);
        if (bad) {
            ps->error = "an environment variable has a bad name";
            return false;
        }
        if (!kv || r->envc >= MAX_ENV || !list_add(&r->env, &r->envc, &cap, kv)) {
            free(kv);
            ps->error = r->envc >= MAX_ENV ? "too many environment variables" : "out of memory";
            return false;
        }
        skip_ws(ps);
        if (ps->p < ps->end && *ps->p == ',') {
            ps->p++;
            continue;
        }
        if (ps->p < ps->end && *ps->p == '}') {
            ps->p++;
            return true;
        }
        ps->error = "',' or '}' was expected";
        return false;
    }
}

static void free_request(Request *r)
{
    free(r->token);
    free(r->cwd);
    free(r->user);
    free_list(r->argv, r->argc);
    free_list(r->env, r->envc);
    memset(r, 0, sizeof(*r));
}

static bool parse_request(const char *text, size_t len, Request *r, const char **error)
{
    Parser ps = { text, text + len, 0 };
    memset(r, 0, sizeof(*r));
    skip_ws(&ps);
    if (ps.p >= ps.end || *ps.p != '{') {
        *error = "the request is no JSON object";
        return false;
    }
    ps.p++;
    skip_ws(&ps);
    if (ps.p < ps.end && *ps.p == '}') {
        ps.p++;
    } else {
        while (1) {
            char *key = parse_string(&ps);
            if (!key) {
                goto fail;
            }
            skip_ws(&ps);
            if (ps.p >= ps.end || *ps.p != ':') {
                free(key);
                ps.error = "':' was expected";
                goto fail;
            }
            ps.p++;
            bool ok;
            if (!strcmp(key, "token") && !r->token) {
                ok = (r->token = parse_string(&ps)) != 0;
            } else if (!strcmp(key, "cwd") && !r->cwd) {
                ok = (r->cwd = parse_string(&ps)) != 0;
            } else if (!strcmp(key, "user") && !r->user) {
                ok = (r->user = parse_string(&ps)) != 0;
            } else if (!strcmp(key, "argv") && !r->argv) {
                ok = parse_string_array(&ps, &r->argv, &r->argc);
            } else if (!strcmp(key, "env") && !r->env) {
                ok = parse_env(&ps, r);
            } else {
                ok = skip_value(&ps, 0);
            }
            free(key);
            if (!ok) {
                goto fail;
            }
            skip_ws(&ps);
            if (ps.p < ps.end && *ps.p == ',') {
                ps.p++;
                continue;
            }
            if (ps.p < ps.end && *ps.p == '}') {
                ps.p++;
                break;
            }
            ps.error = "',' or '}' was expected";
            goto fail;
        }
    }
    skip_ws(&ps);
    if (ps.p != ps.end) {
        *error = "the request has more after its object";
        free_request(r);
        return false;
    }
    return true;
fail:
    *error = ps.error ? ps.error : "the request is no valid JSON";
    free_request(r);
    return false;
}

static void json_string(Buf *b, const char *s)
{
    buf_add(b, "\"", 1);
    for (; *s; s++) {
        unsigned char c = (unsigned char)*s;
        char esc[8];
        if (c == '"' || c == '\\') {
            esc[0] = '\\';
            esc[1] = (char)c;
            buf_add(b, esc, 2);
        } else if (c < 0x20) {
            snprintf(esc, sizeof(esc), "\\u%04x", c);
            buf_add(b, esc, 6);
        } else {
            buf_add(b, s, 1);
        }
    }
    buf_add(b, "\"", 1);
}

/* ------------------------------------------------------------------ the token */

static char token[65];

/* Reads the token, or makes one where there is none: 32 random bytes in hex, readable by root. */
static bool load_token(void)
{
    struct stat st;
    if (stat(TOKEN_DIR, &st) != 0) {
        mkdir(TOKEN_DIR, 0700);
    }
    chmod(TOKEN_DIR, 0700);
    int fd = open(TOKEN_FILE, O_RDONLY | O_CLOEXEC);
    if (fd >= 0) {
        char t[65];
        ssize_t n = read(fd, t, 64);
        close(fd);
        bool ok = n == 64;
        for (int i = 0; ok && i < 64; i++) {
            ok = hexval(t[i]) >= 0;
        }
        if (ok) {
            memcpy(token, t, 64);
            token[64] = 0;
            chmod(TOKEN_FILE, 0600);
            return true;
        }
    }
    uint8_t raw[32];
    arc4random_buf(raw, sizeof(raw));
    for (int i = 0; i < 32; i++) {
        token[i * 2] = "0123456789abcdef"[raw[i] >> 4];
        token[i * 2 + 1] = "0123456789abcdef"[raw[i] & 15];
    }
    token[64] = 0;
    fd = open(TOKEN_FILE ".new", O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0600);
    if (fd < 0) {
        say("cannot write %s: %s", TOKEN_FILE, strerror(errno));
        return false;
    }
    bool ok = write_all(fd, token, 64) && write_all(fd, "\n", 1);
    close(fd);
    if (!ok || rename(TOKEN_FILE ".new", TOKEN_FILE) != 0) {
        say("cannot write %s: %s", TOKEN_FILE, strerror(errno));
        return false;
    }
    say("made a new token");
    return true;
}

static bool token_matches(const char *given)
{
    if (!given || strlen(given) != 64) {
        return false;
    }
    unsigned diff = 0;
    for (int i = 0; i < 64; i++) {
        diff |= (unsigned)(given[i] ^ token[i]);
    }
    return diff == 0;
}

/* ------------------------------------------------------------------ users */

/* The user a request runs as: the one it names, else the one at the screen, else uid 501. */
static struct passwd *pick_user(const char *name, const char **error)
{
    struct passwd *pw = 0;
    if (name && *name) {
        pw = getpwnam(name);
        if (!pw) {
            char *end;
            long uid = strtol(name, &end, 10);
            if (*end == 0 && uid > 0) {
                pw = getpwuid((uid_t)uid);
            }
        }
        if (!pw) {
            *error = "macOS has no user of that name";
            return 0;
        }
    } else {
        struct stat st;
        if (stat("/dev/console", &st) == 0 && st.st_uid >= 501) {
            pw = getpwuid(st.st_uid);
        }
        if (!pw) {
            pw = getpwuid(501);
        }
        if (!pw) {
            *error = "nobody is signed in to macOS, and it has no user to run the program as";
            return 0;
        }
    }
    if (pw->pw_uid < 501) {
        *error = "programs run as a person's account, not as one of macOS's system accounts";
        return 0;
    }
    return pw;
}

/* ------------------------------------------------------------------ one connection */

static void answer(int sock, Buf *b)
{
    buf_add(b, "\n", 1);
    write_all(sock, b->data + b->off, buf_pending(b));
    free(b->data);
    memset(b, 0, sizeof(*b));
}

static void refuse(int sock, const char *error)
{
    Buf b = { 0 };
    buf_add(&b, "{\"ok\":false,\"error\":", 20);
    json_string(&b, error);
    buf_add(&b, "}", 1);
    answer(sock, &b);
}

/* The request line, read within @timeout_ms; byte by byte, since frames follow it. */
static char *read_line(int sock, size_t *len, int timeout_ms)
{
    Buf b = { 0 };
    int64_t deadline = now_ms() + timeout_ms;
    while (1) {
        int64_t left = deadline - now_ms();
        if (left <= 0) {
            break;
        }
        struct pollfd pf = { sock, POLLIN, 0 };
        int r = poll(&pf, 1, (int)left);
        if (r < 0 && errno == EINTR) {
            continue;
        }
        if (r <= 0) {
            break;
        }
        char c;
        ssize_t n = read(sock, &c, 1);
        if (n < 0 && (errno == EINTR || errno == EAGAIN)) {
            continue;
        }
        if (n <= 0) {
            break;
        }
        if (c == '\n') {
            if (!buf_add(&b, "", 1)) {
                break;
            }
            *len = b.len - 1;
            return b.data;
        }
        if (b.len >= REQUEST_MAX || !buf_add(&b, &c, 1)) {
            break;
        }
    }
    free(b.data);
    return 0;
}

/* Ends the program's process group: SIGTERM, up to 5 seconds, then SIGKILL. */
static void end_group(pid_t pid, bool reaped)
{
    killpg(pid, SIGTERM);
    if (!reaped) {
        kill(pid, SIGTERM);
        for (int i = 0; i < 50; i++) {
            int st;
            pid_t w = waitpid(pid, &st, WNOHANG);
            if (w == pid || (w < 0 && errno == ECHILD)) {
                break;
            }
            usleep(100000);
        }
    } else {
        usleep(300000);
    }
    killpg(pid, SIGKILL);
    if (!reaped) {
        kill(pid, SIGKILL);
        waitpid(pid, 0, 0);
    }
}

static int name_len(const char *kv)
{
    int i = 0;
    while (kv[i] && kv[i] != '=') {
        i++;
    }
    return i;
}

static void serve_connection(int sock)
{
    Request req;
    const char *error = 0;
    size_t len = 0;
    char *line = read_line(sock, &len, 15000);
    if (!line) {
        return;
    }
    bool parsed = parse_request(line, len, &req, &error);
    free(line);
    if (!parsed) {
        refuse(sock, error);
        return;
    }
    load_token();
    if (!token_matches(req.token)) {
        usleep(250000);
        say("refused a connection with a wrong token");
        refuse(sock, "the token is wrong");
        free_request(&req);
        return;
    }
    if (req.argc == 0) {
        refuse(sock, "the request names no program");
        free_request(&req);
        return;
    }
    struct passwd *pw = pick_user(req.user, &error);
    if (!pw) {
        refuse(sock, error);
        free_request(&req);
        return;
    }
    uid_t uid = pw->pw_uid;
    char *user = strdup(pw->pw_name);
    char *home = strdup(pw->pw_dir);
    const char *cwd = req.cwd && *req.cwd ? req.cwd : home;

    int in_p[2], out_p[2], err_p[2];
    if (pipe(in_p) || pipe(out_p) || pipe(err_p)) {
        refuse(sock, "macOS has no pipes left");
        free_request(&req);
        return;
    }
    /* Only the program's own ends reach it, as 0, 1 and 2: dup2 clears the flag on those. Its
       input then ends when vmac-xcode closes its end. */
    for (int i = 0; i < 2; i++) {
        set_cloexec(in_p[i]);
        set_cloexec(out_p[i]);
        set_cloexec(err_p[i]);
    }
    /* The environment: a plain one, with what the request sets over it. */
    static char *base[] = {
        "PATH=/usr/bin:/bin:/usr/sbin:/sbin:/opt/homebrew/bin:/usr/local/bin",
        "LANG=en_US.UTF-8",
        "NSUnbufferedIO=YES",
    };
    char *envp[MAX_ENV + 8];
    int envn = 0;
    for (size_t i = 0; i < sizeof(base) / sizeof(base[0]); i++) {
        int kl = name_len(base[i]);
        bool overridden = false;
        for (int j = 0; j < req.envc && !overridden; j++) {
            overridden = name_len(req.env[j]) == kl && !strncmp(req.env[j], base[i], (size_t)kl);
        }
        if (!overridden) {
            envp[envn++] = base[i];
        }
    }
    for (int j = 0; j < req.envc; j++) {
        envp[envn++] = req.env[j];
    }
    envp[envn] = 0;

    char uidbuf[16];
    snprintf(uidbuf, sizeof(uidbuf), "%u", uid);
    char **args = calloc((size_t)req.argc + 8, sizeof(char *));
    if (!args) {
        refuse(sock, "out of memory");
        free_request(&req);
        return;
    }
    int argn = 0;
    args[argn++] = "/bin/launchctl";
    args[argn++] = "asuser";
    args[argn++] = uidbuf;
    args[argn++] = self_path;
    args[argn++] = "run-as";
    args[argn++] = uidbuf;
    args[argn++] = (char *)cwd;
    for (int i = 0; i < req.argc; i++) {
        args[argn++] = req.argv[i];
    }
    args[argn] = 0;

    pid_t pid = fork();
    if (pid < 0) {
        refuse(sock, "macOS could not start the program");
        free(args);
        free_request(&req);
        return;
    }
    if (pid == 0) {
        signal(SIGPIPE, SIG_DFL);
        signal(SIGCHLD, SIG_DFL);
        dup2(in_p[0], 0);
        dup2(out_p[1], 1);
        dup2(err_p[1], 2);
        /* A session and process group of its own, which run-as and the program stay in. */
        setsid();
        execve(args[0], args, envp);
        _exit(127);
    }
    free(args);
    close(in_p[0]);
    close(out_p[1]);
    close(err_p[1]);
    int to_prog = in_p[1], from_out = out_p[0], from_err = err_p[0];
    set_nonblock(to_prog);
    set_nonblock(from_out);
    set_nonblock(from_err);

    {
        Buf b = { 0 };
        char num[64];
        buf_add(&b, "{\"ok\":true,\"pid\":", 17);
        snprintf(num, sizeof(num), "%d,\"uid\":%u,\"user\":", (int)pid, uid);
        buf_add(&b, num, strlen(num));
        json_string(&b, user);
        buf_add(&b, ",\"home\":", 8);
        json_string(&b, home);
        buf_add(&b, ",\"version\":", 11);
        json_string(&b, VMAC_VERSION);
        buf_add(&b, "}", 1);
        answer(sock, &b);
    }
    say("%s runs %s in %s, pid %d", user, req.argv[0], cwd, (int)pid);
    set_nonblock(sock);

    Buf to_sock = { 0 }, from_sock = { 0 }, to_in = { 0 };
    bool in_open = true, in_closing = false, out_open = true, err_open = true, sock_open = true;
    bool exited = false;
    int status = 0;
    int64_t exited_at = 0;
    static char chunk[65536];

    while (sock_open) {
        if (!exited) {
            int st;
            pid_t w = waitpid(pid, &st, WNOHANG);
            if (w == pid || (w < 0 && errno == ECHILD)) {
                exited = true;
                status = w == pid ? st : 0;
                exited_at = now_ms();
            }
        }
        /* Once the program ended, what is left of its output goes out; children it left behind
           that still hold the pipes are not waited for. */
        if (exited && ((!out_open && !err_open) || now_ms() - exited_at > 500)) {
            break;
        }
        bool backlog = buf_pending(&to_sock) > OUT_HIGH;
        struct pollfd pf[4];
        int n = 0, i_out = -1, i_err = -1, i_in = -1;
        pf[n++] = (struct pollfd){ sock, (short)(POLLIN | (buf_pending(&to_sock) ? POLLOUT : 0)), 0 };
        if (out_open && !backlog) {
            i_out = n;
            pf[n++] = (struct pollfd){ from_out, POLLIN, 0 };
        }
        if (err_open && !backlog) {
            i_err = n;
            pf[n++] = (struct pollfd){ from_err, POLLIN, 0 };
        }
        if (in_open && buf_pending(&to_in)) {
            i_in = n;
            pf[n++] = (struct pollfd){ to_prog, POLLOUT, 0 };
        }
        int r = poll(pf, (unsigned)n, exited ? 50 : 200);
        if (r < 0 && errno != EINTR) {
            break;
        }
        if (r <= 0) {
            continue;
        }
        /* the program's output and errors */
        int idxs[2] = { i_out, i_err };
        for (int k = 0; k < 2; k++) {
            int idx = idxs[k];
            if (idx < 0 || !(pf[idx].revents & (POLLIN | POLLHUP | POLLERR))) {
                continue;
            }
            ssize_t got = read(pf[idx].fd, chunk, sizeof(chunk));
            if (got > 0) {
                if (!add_frame(&to_sock, k == 0 ? OUT_STDOUT : OUT_STDERR, chunk, (uint32_t)got)) {
                    sock_open = false;
                }
            } else if (got == 0 || (errno != EAGAIN && errno != EINTR)) {
                if (k == 0) {
                    out_open = false;
                    close(from_out);
                } else {
                    err_open = false;
                    close(from_err);
                }
            }
        }
        /* to the client */
        if ((pf[0].revents & POLLOUT) && buf_pending(&to_sock)) {
            ssize_t w = write(sock, to_sock.data + to_sock.off, buf_pending(&to_sock));
            if (w > 0) {
                to_sock.off += (size_t)w;
            } else if (w < 0 && errno != EAGAIN && errno != EINTR) {
                sock_open = false;
                break;
            }
        }
        /* from the client */
        if (pf[0].revents & (POLLIN | POLLHUP | POLLERR)) {
            if (!buf_reserve(&from_sock, sizeof(chunk))) {
                sock_open = false;
                break;
            }
            ssize_t got = read(sock, from_sock.data + from_sock.len, sizeof(chunk));
            if (got > 0) {
                from_sock.len += (size_t)got;
            } else if (got == 0 || (errno != EAGAIN && errno != EINTR)) {
                sock_open = false;
                break;
            }
            while (buf_pending(&from_sock) >= 5) {
                const uint8_t *h = (const uint8_t *)from_sock.data + from_sock.off;
                uint32_t flen = (uint32_t)h[1] | (uint32_t)h[2] << 8 | (uint32_t)h[3] << 16 |
                                (uint32_t)h[4] << 24;
                if (flen > FRAME_MAX) {
                    sock_open = false;
                    break;
                }
                if (buf_pending(&from_sock) < 5 + (size_t)flen) {
                    break;
                }
                uint8_t type = h[0];
                const uint8_t *payload = h + 5;
                if (type == IN_DATA && in_open && !in_closing) {
                    if (!buf_add(&to_in, payload, flen)) {
                        sock_open = false;
                        break;
                    }
                } else if (type == IN_EOF) {
                    in_closing = true;
                } else if (type == IN_SIGNAL && flen == 4) {
                    int sig = (int)((uint32_t)payload[0] | (uint32_t)payload[1] << 8 |
                                    (uint32_t)payload[2] << 16 | (uint32_t)payload[3] << 24);
                    if (sig > 0 && sig < 32) {
                        killpg(pid, sig);
                    }
                }
                /* IN_NOOP and unknown types: nothing */
                from_sock.off += 5 + (size_t)flen;
            }
        }
        /* to the program */
        if (i_in >= 0 && (pf[i_in].revents & (POLLOUT | POLLERR | POLLHUP))) {
            ssize_t w = write(to_prog, to_in.data + to_in.off, buf_pending(&to_in));
            if (w > 0) {
                to_in.off += (size_t)w;
            } else if (w < 0 && errno != EAGAIN && errno != EINTR) {
                /* the program closed its input */
                to_in.off = to_in.len;
                close(to_prog);
                in_open = false;
            }
        }
        if (in_open && in_closing && !buf_pending(&to_in)) {
            close(to_prog);
            in_open = false;
        }
    }

    if (!sock_open) {
        say("the client of pid %d left: its programs end", (int)pid);
        end_group(pid, exited);
        return;
    }
    if (!exited) {
        end_group(pid, false);
    }
    int32_t code = (status & 0x7f) ? -(int32_t)(status & 0x7f) : (int32_t)((status >> 8) & 0xff);
    uint8_t c4[4] = { (uint8_t)code, (uint8_t)((uint32_t)code >> 8), (uint8_t)((uint32_t)code >> 16),
                      (uint8_t)((uint32_t)code >> 24) };
    add_frame(&to_sock, OUT_EXIT, c4, 4);
    if (buf_pending(&to_sock)) {
        write_all(sock, to_sock.data + to_sock.off, buf_pending(&to_sock));
    }
    shutdown(sock, SHUT_WR);
    /* The client closes once it has the end: waiting for that keeps the last frame from being lost
       to a reset. */
    int64_t deadline = now_ms() + 2000;
    while (now_ms() < deadline) {
        struct pollfd pf = { sock, POLLIN, 0 };
        if (poll(&pf, 1, 100) > 0) {
            ssize_t got = read(sock, chunk, sizeof(chunk));
            if (got == 0 || (got < 0 && errno != EAGAIN && errno != EINTR)) {
                break;
            }
        }
    }
    say("pid %d ended with %d", (int)pid, (int)code);
    if (in_open) {
        close(to_prog);
    }
    free_request(&req);
}

/* ------------------------------------------------------------------ the service */

static int serve(int port)
{
    signal(SIGPIPE, SIG_IGN);
    /* The connections' processes are reaped as they end. */
    signal(SIGCHLD, SIG_IGN);
    say("vmac-xcode %s starts on port %d", VMAC_VERSION, port);
    while (!load_token()) {
        sleep(5);
    }
    int ls = -1;
    while (1) {
        if (ls < 0) {
            ls = socket(AF_INET, SOCK_STREAM, 0);
            if (ls < 0) {
                say("socket: %s", strerror(errno));
                sleep(5);
                continue;
            }
            set_cloexec(ls);
            int one = 1;
            setsockopt(ls, SOL_SOCKET, SO_REUSEADDR, &one, sizeof(one));
            struct sockaddr_in a;
            memset(&a, 0, sizeof(a));
            a.sin_len = sizeof(a);
            a.sin_family = AF_INET;
            a.sin_port = port_be(port);
            if (bind(ls, (struct sockaddr *)&a, sizeof(a)) != 0 || listen(ls, 64) != 0) {
                say("cannot listen on port %d: %s", port, strerror(errno));
                close(ls);
                ls = -1;
                sleep(5);
                continue;
            }
        }
        int c = accept(ls, 0, 0);
        if (c < 0) {
            if (errno != EINTR) {
                say("accept: %s", strerror(errno));
                usleep(200000);
            }
            continue;
        }
        set_cloexec(c);
        int one = 1;
        setsockopt(c, SOL_SOCKET, SO_NOSIGPIPE, &one, sizeof(one));
        setsockopt(c, SOL_SOCKET, SO_KEEPALIVE, &one, sizeof(one));
        setsockopt(c, IPPROTO_TCP, TCP_NODELAY, &one, sizeof(one));
        pid_t p = fork();
        if (p == 0) {
            close(ls);
            signal(SIGCHLD, SIG_DFL);
            serve_connection(c);
            close(c);
            _exit(0);
        }
        if (p < 0) {
            say("fork: %s", strerror(errno));
        }
        close(c);
    }
}

/* run-as UID DIR PROGRAM [ARGUMENT...]: becomes the user and runs the program. launchctl asuser
   started this in the user's session, as root; the process group is the one serve_connection made. */
static int run_as(int argc, char **argv)
{
    char msg[1200];
    if (argc < 5) {
        return 2;
    }
    char *end;
    long uid = strtol(argv[2], &end, 10);
    struct passwd *pw = *end == 0 && uid >= 501 ? getpwuid((uid_t)uid) : 0;
    if (!pw) {
        snprintf(msg, sizeof(msg), "vmac-xcode: macOS has no user %s\n", argv[2]);
        (void)!write(2, msg, strlen(msg));
        return 126;
    }
    char *name = strdup(pw->pw_name), *home = strdup(pw->pw_dir);
    char *shell = strdup(pw->pw_shell && *pw->pw_shell ? pw->pw_shell : "/bin/zsh");
    gid_t gid = pw->pw_gid;
    if (initgroups(name, (int)gid) != 0 || setgid(gid) != 0 || setuid((uid_t)uid) != 0 ||
        getuid() != (uid_t)uid || geteuid() != (uid_t)uid) {
        snprintf(msg, sizeof(msg), "vmac-xcode: cannot become %s: %s\n", name, strerror(errno));
        (void)!write(2, msg, strlen(msg));
        return 126;
    }
    setenv("HOME", home, 1);
    setenv("USER", name, 1);
    setenv("LOGNAME", name, 1);
    setenv("SHELL", shell, 1);
    char tmp[1024];
    size_t tl = confstr(_CS_DARWIN_USER_TEMP_DIR, tmp, sizeof(tmp));
    if (tl > 1 && tl <= sizeof(tmp)) {
        setenv("TMPDIR", tmp, 1);
    }
    if (chdir(argv[3]) != 0) {
        snprintf(msg, sizeof(msg), "vmac-xcode: cannot open the folder %s: %s\n", argv[3], strerror(errno));
        (void)!write(2, msg, strlen(msg));
        return 126;
    }
    execvp(argv[4], &argv[4]);
    snprintf(msg, sizeof(msg), "vmac-xcode: cannot run %s: %s\n", argv[4], strerror(errno));
    (void)!write(2, msg, strlen(msg));
    return 127;
}

int main(int argc, char **argv)
{
    if (argc > 0 && argv[0][0] == '/' && strlen(argv[0]) < sizeof(self_path)) {
        memcpy(self_path, argv[0], strlen(argv[0]) + 1);
    }
    if (argc >= 2 && !strcmp(argv[1], "--version")) {
        const char *v = "vmac-xcode " VMAC_VERSION "\n";
        (void)!write(1, v, strlen(v));
        return 0;
    }
    if (argc >= 2 && !strcmp(argv[1], "run-as")) {
        return run_as(argc, argv);
    }
    if (argc >= 2 && !strcmp(argv[1], "serve")) {
        int port = DEFAULT_PORT;
        const char *log = 0;
        for (int i = 2; i < argc; i++) {
            if (!strcmp(argv[i], "--log") && i + 1 < argc) {
                log = argv[++i];
            } else {
                port = (int)strtol(argv[i], 0, 10);
            }
        }
        if (port <= 0 || port > 65535) {
            port = DEFAULT_PORT;
        }
        if (log) {
            struct stat st;
            /* The last 1 MB of messages and the 1 MB before them */
            if (stat(log, &st) == 0 && st.st_size > 1024 * 1024) {
                char old[1100];
                snprintf(old, sizeof(old), "%s.1", log);
                rename(log, old);
            }
            int fd = open(log, O_WRONLY | O_CREAT | O_APPEND | O_CLOEXEC, 0644);
            if (fd >= 0) {
                dup2(fd, 2);
                close(fd);
            }
            int null = open("/dev/null", O_RDWR | O_CLOEXEC);
            if (null >= 0) {
                dup2(null, 0);
                dup2(null, 1);
                close(null);
            }
        }
        if (geteuid() != 0) {
            say("vmac-xcode serve runs as root, started by macOS's guest agent");
            return 1;
        }
        /* A session of its own: what ends the agent's process group leaves the service be. */
        setsid();
        return serve(port);
    }
    const char *u = "usage: vmac-xcode serve [PORT] [--log FILE] | run-as UID DIR PROGRAM [ARGUMENT...] | --version\n";
    (void)!write(2, u, strlen(u));
    return 2;
}
