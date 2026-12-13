// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

/*
 * vMac-M's agent in macOS. It runs in the session of the person at the screen (a LaunchAgent) and
 * talks to vMac-M on Windows through the VM's serial port com.vmac-m.agent, which macOS shows as
 * /dev/cu.com.vmac-m.agent. It shares the clipboard both ways, tells vMac-M where macOS's windows
 * are, so Windows can show each in a window of its own (Coherence), and acts on macOS's windows
 * for it. It tells vMac-M of macOS's notifications, which Windows shows as its own, drops into
 * macOS's windows what a person drags there from Windows, hands Windows what a person drags out of
 * them, and points Docker's command line at the Docker of Windows where vMac-M offers it.
 *
 * A frame on the port: "VMAC", the payload's length (32 bits), its type (16 bits), 16 bits that are
 * zero; then the payload: the length of a JSON object (32 bits), the object, and binary data after
 * it. All numbers are little-endian.
 *
 * vMac-M is free software under the GNU General Public License, version 2 or later.
 */

#include <stdarg.h>
#include "sdk.h"

int vsnprintf(char *buf, size_t n, const char *fmt, va_list args);

#define AGENT_VERSION "1.0.0"
#define PORT_PATH "/dev/cu.com.vmac-m.agent"
#define FRAME_MAGIC 0x43414D56u /* "VMAC" */
#define MAX_PAYLOAD (320u * 1024 * 1024)
#define CLIPBOARD_LIMIT (64u * 1024 * 1024)

enum {
    MSG_HELLO = 1, MSG_CONFIG = 2, MSG_CLIPBOARD = 3, MSG_WINDOWS = 4, MSG_ICON_REQUEST = 5,
    MSG_ICON = 6, MSG_CURSOR = 7, MSG_ACTIVATE = 8, MSG_OPEN = 9, MSG_LOG = 10, MSG_PING = 11,
    MSG_PONG = 12, MSG_PERMISSIONS = 13, MSG_CLOSE = 14, MSG_FRAME = 15, MSG_QUIT_APP = 16,
    MSG_MINIMIZE = 17, MSG_NOTIFICATIONS = 18, MSG_NOTIFICATION_ACTION = 19, MSG_DROP = 20,
    MSG_DROPPED = 21, MSG_DRAG = 22, MSG_EXPORT = 23, MSG_EXPORTED = 24, MSG_DROPPING = 25,
    MSG_OPEN_IN_WINDOWS = 26, MSG_OPENED_IN_WINDOWS = 27, MSG_NOTE = 28, MSG_WINDOW_PICTURES = 29,
    MSG_WINDOWS_MOVED = 30,
};

/* ------------------------------------------------------------------------------ helpers */

static id Cls(const char *name) { return objc_getClass(name); }

static id Str(const char *s) { return s ? [Cls("NSString") stringWithUTF8String:s] : nil; }

static id Num(long long v) { return [Cls("NSNumber") numberWithLongLong:v]; }

static id Dbl(double v) { return [Cls("NSNumber") numberWithDouble:v]; }

static id Bool(bool v) { return [Cls("NSNumber") numberWithBool:v]; }

static id Dict(void) { return [[Cls("NSMutableDictionary") alloc] init]; }

static id Array(void) { return [[Cls("NSMutableArray") alloc] init]; }

static uint64_t NowMs(void)
{
    static mach_timebase_info_data_t base;
    if (!base.denom) {
        mach_timebase_info(&base);
    }
    return mach_absolute_time() * base.numer / base.denom / 1000000;
}

static char g_home[1024];
static int g_log = -1;

static void Log(const char *fmt, ...)
{
    char line[2048];
    va_list args;
    int n;

    va_start(args, fmt);
    n = vsnprintf(line, sizeof(line) - 1, fmt, args);
    va_end(args);
    if (n < 0) {
        return;
    }
    if (n > (int)sizeof(line) - 2) {
        n = sizeof(line) - 2;
    }
    line[n++] = '\n';
    if (g_log >= 0) {
        write(g_log, line, n);
    }
}

static void OpenLog(void)
{
    char dir[1100], path[1200];
    snprintf(dir, sizeof(dir), "%s/Library/Logs/vMac-M", g_home);
    mkdir(dir, 0755);
    snprintf(path, sizeof(path), "%s/agent.log", dir);
    /* A fresh log at each start keeps it small. */
    g_log = open(path, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0644);
}

/* A C string of an NSString, valid while the string lives */
static const char *CStr(id s) { return s ? [s UTF8String] : ""; }

/* ------------------------------------------------------------------------- the port */

static int g_fd = -1;
static volatile int g_reader_stop;
static volatile int g_reader_running;
static volatile int g_port_broken;
static bool g_configured;           /* vMac-M answered our hello */
static uint64_t g_last_hello;
static uint64_t g_last_ping;        /* vMac-M's last ping, or its configuration */

typedef struct Message {
    struct Message *next;
    uint16_t type;
    id json;                        /* NSDictionary, or nil */
    uint8_t *data;                  /* the binary part */
    uint32_t data_len;
} Message;

static pthread_mutex_t g_queue_lock;
static Message *g_queue_head, *g_queue_tail;

static void Enqueue(Message *m)
{
    pthread_mutex_lock(&g_queue_lock);
    m->next = NULL;
    if (g_queue_tail) {
        g_queue_tail->next = m;
    } else {
        g_queue_head = m;
    }
    g_queue_tail = m;
    pthread_mutex_unlock(&g_queue_lock);
}

static Message *Dequeue(void)
{
    Message *m;
    pthread_mutex_lock(&g_queue_lock);
    m = g_queue_head;
    if (m) {
        g_queue_head = m->next;
        if (!g_queue_head) {
            g_queue_tail = NULL;
        }
    }
    pthread_mutex_unlock(&g_queue_lock);
    return m;
}

static void FreeMessage(Message *m)
{
    m->json = nil;
    free(m->data);
    free(m);
}

static uint32_t Le32(const uint8_t *p)
{
    return p[0] | (uint32_t)p[1] << 8 | (uint32_t)p[2] << 16 | (uint32_t)p[3] << 24;
}

static void PutLe32(uint8_t *p, uint32_t v)
{
    p[0] = v; p[1] = v >> 8; p[2] = v >> 16; p[3] = v >> 24;
}

/* Turns a frame's payload into a message for the main thread. */
static void Deliver(uint16_t type, const uint8_t *payload, uint32_t len)
{
    @autoreleasepool {
        Message *m = calloc(1, sizeof(*m));
        uint32_t json_len = len >= 4 ? Le32(payload) : 0;
        if (!m || json_len > len - (len >= 4 ? 4 : 0)) {
            free(m);
            return;
        }
        m->type = type;
        if (json_len) {
            id data = [Cls("NSData") dataWithBytes:payload + 4 length:json_len];
            m->json = [Cls("NSJSONSerialization") JSONObjectWithData:data options:0 error:NULL];
        }
        if (len > 4 + json_len) {
            m->data_len = len - 4 - json_len;
            m->data = malloc(m->data_len);
            if (!m->data) {
                free(m);
                return;
            }
            memcpy(m->data, payload + 4 + json_len, m->data_len);
        }
        Enqueue(m);
    }
}

static void *ReaderThread(void *arg)
{
    int fd = (int)(intptr_t)arg;
    uint8_t *buf = NULL;
    size_t cap = 0, used = 0;

    while (!g_reader_stop) {
        struct pollfd p = { fd, POLLIN, 0 };
        int r = poll(&p, 1, 250);
        if (r < 0 && errno != EINTR) {
            break;
        }
        if (r <= 0) {
            continue;
        }
        if (p.revents & (POLLERR | POLLNVAL)) {
            break;
        }
        if (cap - used < 65536) {
            size_t ncap = cap ? cap * 2 : 262144;
            uint8_t *nbuf = realloc(buf, ncap);
            if (!nbuf) {
                break;
            }
            buf = nbuf;
            cap = ncap;
        }
        ssize_t n = read(fd, buf + used, cap - used);
        if (n < 0) {
            if (errno == EAGAIN || errno == EINTR) {
                continue;
            }
            break;
        }
        if (n == 0) {
            usleep(20000);
            continue;
        }
        used += n;
        /* Whole frames, from the first magic on: what comes before it is not ours. */
        size_t off = 0;
        while (used - off >= 12) {
            if (Le32(buf + off) != FRAME_MAGIC) {
                off++;
                continue;
            }
            uint32_t len = Le32(buf + off + 4);
            uint16_t type = buf[off + 8] | buf[off + 9] << 8;
            if (len > MAX_PAYLOAD) {
                off++;
                continue;
            }
            if (used - off - 12 < len) {
                if (cap < 12 + (size_t)len) {
                    size_t ncap = 12 + (size_t)len + 65536;
                    memmove(buf, buf + off, used - off);
                    used -= off;
                    off = 0;
                    uint8_t *nbuf = realloc(buf, ncap);
                    if (!nbuf) {
                        goto out;
                    }
                    buf = nbuf;
                    cap = ncap;
                }
                break;
            }
            Deliver(type, buf + off + 12, len);
            off += 12 + len;
        }
        if (off) {
            memmove(buf, buf + off, used - off);
            used -= off;
        }
    }
out:
    free(buf);
    g_port_broken = 1;
    g_reader_running = 0;
    return NULL;
}

static void ClosePort(void)
{
    if (g_fd < 0) {
        return;
    }
    g_reader_stop = 1;
    while (g_reader_running) {
        usleep(10000);
    }
    close(g_fd);
    g_fd = -1;
    g_configured = false;
    Log("closed the port");
}

static bool OpenPort(void)
{
    struct termios t;
    pthread_t thread;
    int fd = open(PORT_PATH, O_RDWR | O_NOCTTY | O_NONBLOCK | O_EXLOCK | O_CLOEXEC);

    if (fd < 0 && errno != EBUSY && errno != EAGAIN) {
        /* A device that takes no lock: the console check keeps one agent on the port. */
        fd = open(PORT_PATH, O_RDWR | O_NOCTTY | O_NONBLOCK | O_CLOEXEC);
    }
    if (fd < 0) {
        return false;
    }
    /* Raw bytes: no echo, no line ends turned into others. */
    if (tcgetattr(fd, &t) == 0) {
        cfmakeraw(&t);
        tcsetattr(fd, TCSANOW, &t);
    }
    tcflush(fd, TCIOFLUSH);
    g_fd = fd;
    g_port_broken = 0;
    g_reader_stop = 0;
    g_reader_running = 1;
    if (pthread_create(&thread, NULL, ReaderThread, (void *)(intptr_t)fd) != 0) {
        g_reader_running = 0;
        close(fd);
        g_fd = -1;
        return false;
    }
    pthread_detach(thread);
    Log("opened the port");
    return true;
}

/* Writes all of @data, or gives the port up where vMac-M takes nothing for 10 seconds. */
static bool WriteAll(const uint8_t *data, size_t len)
{
    uint64_t stalled_since = 0;

    while (len) {
        ssize_t n;
        struct pollfd p = { g_fd, POLLOUT, 0 };
        if (g_fd < 0) {
            return false;
        }
        if (poll(&p, 1, 1000) <= 0 || !(p.revents & POLLOUT)) {
            if (!stalled_since) {
                stalled_since = NowMs();
            } else if (NowMs() - stalled_since > 10000) {
                g_port_broken = 1;
                return false;
            }
            continue;
        }
        n = write(g_fd, data, len);
        if (n < 0) {
            if (errno == EAGAIN || errno == EINTR) {
                continue;
            }
            g_port_broken = 1;
            return false;
        }
        stalled_since = 0;
        data += n;
        len -= n;
    }
    return true;
}

/* Sends a message: its JSON object, and binary parts after it. */
static bool Send(uint16_t type, id json, const void *const *parts, const size_t *part_lens,
                 int nparts)
{
    @autoreleasepool {
        id data = json ? [Cls("NSJSONSerialization") dataWithJSONObject:json options:0
                                                                    error:NULL] : nil;
        uint32_t json_len = data ? (uint32_t)[data length] : 0;
        size_t total = 4 + json_len;
        uint8_t header[16];
        int i;

        if (g_fd < 0) {
            return false;
        }
        for (i = 0; i < nparts; i++) {
            total += part_lens[i];
        }
        if (total > MAX_PAYLOAD) {
            Log("a message of %zu bytes is too large for the port", total);
            return false;
        }
        PutLe32(header, FRAME_MAGIC);
        PutLe32(header + 4, (uint32_t)total);
        header[8] = type;
        header[9] = type >> 8;
        header[10] = header[11] = 0;
        PutLe32(header + 12, json_len);
        if (!WriteAll(header, 16) || (json_len && !WriteAll([data bytes], json_len))) {
            return false;
        }
        for (i = 0; i < nparts; i++) {
            if (part_lens[i] && !WriteAll(parts[i], part_lens[i])) {
                return false;
            }
        }
        return true;
    }
}

static bool SendJson(uint16_t type, id json) { return Send(type, json, NULL, NULL, 0); }

static void Report(const char *fmt, ...)
{
    char text[1024];
    va_list args;
    va_start(args, fmt);
    vsnprintf(text, sizeof(text), fmt, args);
    va_end(args);
    Log("%s", text);
    @autoreleasepool {
        id m = Dict();
        [m setObject:Str(text) forKey:@"text"];
        SendJson(MSG_LOG, m);
    }
}

/* -------------------------------------------------------------------------- the screen */

static id ScreenInfo(void)
{
    CGDirectDisplayID main = CGMainDisplayID();
    CGRect b = CGDisplayBounds(main);
    CGDisplayModeRef mode = CGDisplayCopyDisplayMode(main);
    id s = Dict();
    [s setObject:Dbl(b.origin.x) forKey:@"x"];
    [s setObject:Dbl(b.origin.y) forKey:@"y"];
    [s setObject:Dbl(b.size.width) forKey:@"w"];
    [s setObject:Dbl(b.size.height) forKey:@"h"];
    if (mode) {
        [s setObject:Num(CGDisplayModeGetPixelWidth(mode)) forKey:@"pw"];
        [s setObject:Num(CGDisplayModeGetPixelHeight(mode)) forKey:@"ph"];
        CGDisplayModeRelease(mode);
    }
    return s;
}

static void SendHello(void)
{
    id m = Dict();
    [m setObject:Str(AGENT_VERSION) forKey:@"version"];
    [m setObject:Str(getenv("USER") ? getenv("USER") : "") forKey:@"user"];
    [m setObject:Num(getuid()) forKey:@"uid"];
    [m setObject:Num(getpid()) forKey:@"pid"];
    [m setObject:Str(g_home) forKey:@"home"];
    [m setObject:ScreenInfo() forKey:@"screen"];
    [m setObject:Bool(AXIsProcessTrusted()) forKey:@"accessibility"];
    [m setObject:Bool(CGPreflightScreenCaptureAccess()) forKey:@"screenRecording"];
    SendJson(MSG_HELLO, m);
    g_last_hello = NowMs();
}

/* Whether this session is the one at the screen, rather than one in the background */
static bool OnConsole(void)
{
    CFDictionaryRef d = CGSessionCopyCurrentDictionary();
    bool on = false;
    if (d) {
        CFBooleanRef v = CFDictionaryGetValue(d, CFSTR("kCGSSessionOnConsoleKey"));
        on = v && CFGetTypeID(v) == CFBooleanGetTypeID() && CFBooleanGetValue(v);
        CFRelease(d);
    }
    return on;
}

/* ------------------------------------------------------------------------- the clipboard */

static bool g_share_clipboard;
static NSInteger g_seen_change = -1;    /* the pasteboard's change we know */
static NSInteger g_written_change = -1; /* the change our own write made */
static uint64_t g_last_clipboard_check;
static unsigned g_clipboard_files;

static id Pasteboard(void) { return [Cls("NSPasteboard") generalPasteboard]; }

static bool HasType(id types, id type)
{
    NSUInteger i, n = [types count];
    for (i = 0; i < n; i++) {
        if ([[types objectAtIndex:i] isEqualToString:type]) {
            return true;
        }
    }
    return false;
}

static id PngOfTiff(id tiff)
{
    id rep = tiff ? [Cls("NSBitmapImageRep") imageRepWithData:tiff] : nil;
    return rep ? [rep representationUsingType:NSBitmapImageFileTypePNG
                                   properties:[Cls("NSDictionary") dictionary]] : nil;
}

/* Sends what the pasteboard holds now to vMac-M. */
static void SendClipboard(void)
{
    @autoreleasepool {
        id pb = Pasteboard();
        id types = [pb types];
        id formats = Array();
        const void *parts[16];
        size_t lens[16];
        int n = 0;
        size_t total = 0;
        id keep = Array(); /* keeps the parts' objects alive until they are sent */

        if (!types) {
            return;
        }
        if (HasType(types, @"public.file-url")) {
            id options = Dict();
            [options setObject:Bool(true) forKey:@"NSPasteboardURLReadingFileURLsOnlyKey"];
            id urls = [pb readObjectsForClasses:[Cls("NSArray") arrayWithObject:Cls("NSURL")]
                                        options:options];
            id files = Array();
            NSUInteger i, count = [urls count];
            for (i = 0; i < count && n < 8; i++) {
                id path = [[urls objectAtIndex:i] path];
                id data = [Cls("NSData") dataWithContentsOfFile:path];
                if (!data) {
                    continue; /* a folder, or a file it may not read */
                }
                if (total + [data length] > CLIPBOARD_LIMIT) {
                    Report("The files on the clipboard are larger than %u MB: Windows does not get "
                           "them. A shared folder takes files of any size.", CLIPBOARD_LIMIT >> 20);
                    break;
                }
                id f = Dict();
                [f setObject:[path lastPathComponent] forKey:@"name"];
                [f setObject:Num([data length]) forKey:@"size"];
                [files addObject:f];
                [keep addObject:data];
                parts[n] = [data bytes];
                lens[n++] = [data length];
                total += [data length];
            }
            if ([files count]) {
                id f = Dict();
                [f setObject:@"files" forKey:@"type"];
                [f setObject:files forKey:@"files"];
                [formats addObject:f];
            }
        }
        if (HasType(types, @"public.utf8-plain-text")) {
            id s = [pb stringForType:@"public.utf8-plain-text"];
            const char *c = CStr(s);
            size_t len = strlen(c);
            if (len && total + len <= CLIPBOARD_LIMIT) {
                id f = Dict();
                [f setObject:@"text" forKey:@"type"];
                [f setObject:Num(len) forKey:@"size"];
                [formats addObject:f];
                [keep addObject:s];
                parts[n] = c;
                lens[n++] = len;
                total += len;
            }
        }
        struct { const char *uti, *name; } blobs[] = {
            { "public.rtf", "rtf" }, { "public.html", "html" },
        };
        for (unsigned b = 0; b < 2; b++) {
            id type = Str(blobs[b].uti);
            if (HasType(types, type)) {
                id data = [pb dataForType:type];
                if (data && [data length] && total + [data length] <= CLIPBOARD_LIMIT) {
                    id f = Dict();
                    [f setObject:Str(blobs[b].name) forKey:@"type"];
                    [f setObject:Num([data length]) forKey:@"size"];
                    [formats addObject:f];
                    [keep addObject:data];
                    parts[n] = [data bytes];
                    lens[n++] = [data length];
                    total += [data length];
                }
            }
        }
        id png = nil;
        if (HasType(types, @"public.png")) {
            png = [pb dataForType:@"public.png"];
        } else if (HasType(types, @"public.tiff")) {
            png = PngOfTiff([pb dataForType:@"public.tiff"]);
        }
        if (png && [png length] && total + [png length] <= CLIPBOARD_LIMIT) {
            id f = Dict();
            [f setObject:@"png" forKey:@"type"];
            [f setObject:Num([png length]) forKey:@"size"];
            [formats addObject:f];
            [keep addObject:png];
            parts[n] = [png bytes];
            lens[n++] = [png length];
        }
        /* With no formats, Windows empties its clipboard: macOS's holds nothing it can take. */
        id m = Dict();
        [m setObject:formats forKey:@"formats"];
        Send(MSG_CLIPBOARD, m, parts, lens, n);
        keep = nil;
    }
}

/* What the pasteboard holds, in brief: its items, their types, and the files it names that can be
 * read already (an item's file comes a moment after the item, where its program still writes). */
static id Shape(id pb)
{
    id types = [pb types];
    id shape = Array();
    [shape addObject:Num((long long)[[pb pasteboardItems] count])];
    if (types) {
        [shape addObject:[types componentsJoinedByString:@","]];
        if (HasType(types, @"public.file-url")) {
            id options = Dict();
            [options setObject:Bool(true) forKey:@"NSPasteboardURLReadingFileURLsOnlyKey"];
            [shape addObject:Num((long long)[[pb readObjectsForClasses:[Cls("NSArray") arrayWithObject:Cls("NSURL")]
                                                               options:options] count])];
        }
    }
    return shape;
}

/* A program clears the pasteboard, then writes to it, and macOS counts the clearing alone as a
 * change: what the program writes goes to Windows a moment after the change, and what it adds
 * later still goes within a few seconds. */
static NSInteger g_pending_change = -1;
static uint64_t g_pending_since;
static id g_sent_shape;
static uint64_t g_sent_at;

static void CheckClipboard(void)
{
    uint64_t now = NowMs();
    NSInteger change;
    id pb;

    if (!g_share_clipboard ||
        now - g_last_clipboard_check < (g_pending_change >= 0 || g_sent_shape ? 100 : 250)) {
        return;
    }
    g_last_clipboard_check = now;
    pb = Pasteboard();
    change = [pb changeCount];
    if (change != g_seen_change) {
        g_seen_change = change;
        g_sent_shape = nil;
        g_pending_change = change == g_written_change ? -1 : change; /* not our own write of Windows' */
        g_pending_since = now;
        return;
    }
    if (g_pending_change == change) {
        if (now - g_pending_since >= 150) {
            g_pending_change = -1;
            /* the shape before the read: what is added meanwhile goes again */
            g_sent_shape = Shape(pb);
            g_sent_at = now;
            SendClipboard();
        }
        return;
    }
    if (g_sent_shape && now - g_sent_at < 3000) {
        id shape = Shape(pb);
        if (![shape isEqual:g_sent_shape]) {
            g_sent_shape = shape;
            SendClipboard();
        }
    } else {
        g_sent_shape = nil;
    }
}

static id CacheDir(const char *sub)
{
    char path[1300];
    snprintf(path, sizeof(path), "%s/Library/Caches/vMac-M/%s", g_home, sub);
    return Str(path);
}

/* Puts what Windows copied on the pasteboard. */
static void ReceiveClipboard(Message *m)
{
    @autoreleasepool {
        id formats = [m->json objectForKey:@"formats"];
        NSUInteger i, count = [formats count];
        uint64_t off = 0;
        id pb = Pasteboard();
        id urls = Array();
        bool cleared = false;

        if (!g_share_clipboard) {
            return;
        }
        for (i = 0; i < count; i++) {
            id f = [formats objectAtIndex:i];
            const char *type = CStr([f objectForKey:@"type"]);
            if (!strcmp(type, "files")) {
                id files = [f objectForKey:@"files"];
                NSUInteger j, nfiles = [files count];
                char sub[64];
                snprintf(sub, sizeof(sub), "Clipboard/%u", ++g_clipboard_files);
                id dir = CacheDir(sub);
                [[Cls("NSFileManager") defaultManager] removeItemAtPath:dir error:NULL];
                [[Cls("NSFileManager") defaultManager] createDirectoryAtPath:dir
                    withIntermediateDirectories:YES attributes:nil error:NULL];
                for (j = 0; j < nfiles; j++) {
                    id file = [files objectAtIndex:j];
                    uint64_t size = [[file objectForKey:@"size"] longLongValue];
                    id name = [[file objectForKey:@"name"] lastPathComponent];
                    if (off + size > m->data_len || !name || ![name length]) {
                        return;
                    }
                    id path = [dir stringByAppendingPathComponent:name];
                    id data = [Cls("NSData") dataWithBytes:m->data + off length:size];
                    if ([data writeToFile:path atomically:YES]) {
                        [urls addObject:[Cls("NSURL") fileURLWithPath:path]];
                    }
                    off += size;
                }
                continue;
            }
            uint64_t size = [[f objectForKey:@"size"] longLongValue];
            if (off + size > m->data_len) {
                return;
            }
            id data = [Cls("NSData") dataWithBytes:m->data + off length:size];
            off += size;
            if (!cleared) {
                [pb clearContents];
                cleared = true;
            }
            if (!strcmp(type, "text")) {
                id s = [[Cls("NSString") alloc] initWithBytes:[data bytes] length:size
                                                     encoding:NSUTF8StringEncoding];
                if (s) {
                    [pb setString:s forType:@"public.utf8-plain-text"];
                }
            } else if (!strcmp(type, "html")) {
                [pb setData:data forType:@"public.html"];
            } else if (!strcmp(type, "rtf")) {
                [pb setData:data forType:@"public.rtf"];
            } else if (!strcmp(type, "png")) {
                [pb setData:data forType:@"public.png"];
                id rep = [Cls("NSBitmapImageRep") imageRepWithData:data];
                id tiff = rep ? [rep TIFFRepresentation] : nil;
                if (tiff) {
                    [pb setData:tiff forType:@"public.tiff"];
                }
            }
        }
        if ([urls count]) {
            if (!cleared) {
                [pb clearContents];
            }
            [pb writeObjects:urls];
        } else if (!cleared) {
            /* Windows emptied its clipboard, or copied what macOS can't take: macOS's empties too,
             * so that a paste doesn't bring back what was copied before, a password for one. */
            [pb clearContents];
        }
        g_written_change = [pb changeCount];
        g_seen_change = g_written_change;
        g_pending_change = -1; /* Windows' copy replaced what macOS copied before */
        g_sent_shape = nil;
    }
}

/* ---------------------------------------------------------------------------- windows */

static bool g_coherence;
static uint64_t g_last_windows;
static uint64_t g_last_windows_change;  /* when the list last differed from the one before */

/* Notification Center, whose window over the screen holds the notifications macOS shows: the list
 * of windows says when it is there (the notifications' part is further down). */
static pid_t g_pid;
static bool g_notifications;            /* vMac-M shows macOS's notifications in Windows */
static uint64_t g_nc_window_at;         /* when Notification Center's window was last on the screen */
static pid_t g_nc_pid;
static uint64_t g_nc_pid_at;

static pid_t NotificationCenterPid(void)
{
    uint64_t now = NowMs();
    if (!g_nc_pid_at || now - g_nc_pid_at > 5000) {
        id apps = [Cls("NSRunningApplication")
            runningApplicationsWithBundleIdentifier:@"com.apple.notificationcenterui"];
        g_nc_pid = [apps count] ? [[apps objectAtIndex:0] processIdentifier] : 0;
        g_nc_pid_at = now;
    }
    return g_nc_pid;
}
static uint64_t g_last_cursor;
static id g_last_windows_json;
static NSUInteger g_last_cursor_hash;
static bool g_cursor_known;             /* the pointer's look was read since Coherence began */
static int g_last_cursor_seed;
static pid_t g_front_pid;
static uint64_t g_front_at;
static id g_apps;               /* pid -> { bundle, name } */
id g_activity;                  /* keeps App Nap away while the agent runs */
static long long g_windows_seq;

static id AppInfo(pid_t pid)
{
    id key = Num(pid);
    id info = [g_apps objectForKey:key];
    if (!info) {
        id app = [Cls("NSRunningApplication") runningApplicationWithProcessIdentifier:pid];
        info = Dict();
        if (app) {
            id bundle = [app bundleIdentifier], name = [app localizedName];
            if (bundle) {
                [info setObject:bundle forKey:@"bundle"];
            }
            if (name) {
                [info setObject:name forKey:@"name"];
            }
        }
        [g_apps setObject:info forKey:key];
    }
    return info;
}

static double DictNumber(CFDictionaryRef d, CFStringRef key)
{
    CFNumberRef n = CFDictionaryGetValue(d, key);
    double v = 0;
    if (n && CFGetTypeID(n) == CFNumberGetTypeID()) {
        CFNumberGetValue(n, kCFNumberDoubleType, &v);
    }
    return v;
}

static id DictString(CFDictionaryRef d, CFStringRef key)
{
    CFStringRef s = CFDictionaryGetValue(d, key);
    char buf[1024];
    if (!s || CFGetTypeID(s) != CFStringGetTypeID() ||
        !CFStringGetCString(s, buf, sizeof(buf), kCFStringEncodingUTF8)) {
        return @"";
    }
    return Str(buf);
}

/*
 * Whether macOS let the agent use Accessibility at its start. A process keeps the answer it got
 * first, also for its calls of Accessibility, so a new one asks: "vMac-M Agent --trusted" answers
 * by its exit code. Where it is allowed now, the agent ends, and launchd starts it again at once
 * (KeepAlive), with Accessibility. It asks every two seconds for ten minutes after vMac-M asked
 * macOS for the permission, else every minute.
 */
static bool g_trusted_at_start;
static uint64_t g_last_trust_check;
static uint64_t g_trust_watch_until;
static const char *g_self;

static void CheckTrust(void)
{
    uint64_t now = NowMs();
    char *args[3];
    pid_t child;
    int status = 0;

    if (g_trusted_at_start || !g_self ||
        now - g_last_trust_check < (now < g_trust_watch_until ? 2000 : 60000)) {
        return;
    }
    g_last_trust_check = now;
    args[0] = (char *)g_self;
    args[1] = "--trusted";
    args[2] = NULL;
    if (posix_spawn(&child, g_self, NULL, NULL, args, *_NSGetEnviron()) != 0) {
        return;
    }
    while (waitpid(child, &status, 0) < 0 && errno == EINTR) {
    }
    if ((status & 0x7f) == 0 && ((status >> 8) & 0xff) == 0) {
        Log("macOS allowed Accessibility: the agent starts again with it");
        exit(0);
    }
}

/*
 * The title of window @wid of @pid, at @r, through Accessibility. macOS puts the titles of other
 * programs' windows into its window list only for one with Screen Recording, which it offers an app
 * but never a program such as the agent. A window's title is asked again a second after the last
 * time, and an app gets a fifth of a second to answer.
 */
#define TITLES 128
static struct {
    CGWindowID wid;
    uint64_t at;
    char title[512];
} g_titles[TITLES];

static id AXTitleOf(pid_t pid, CGWindowID wid, CGRect r)
{
    uint64_t now = NowMs();
    int i, slot = -1, oldest = 0;

    for (i = 0; i < TITLES; i++) {
        if (g_titles[i].wid == wid) {
            slot = i;
            break;
        }
        if (g_titles[i].at < g_titles[oldest].at) {
            oldest = i;
        }
    }
    /* Not while the mouse button is down: a window that is dragged is told of often, and this takes long. */
    if (slot >= 0 && (now - g_titles[slot].at < 1000 || CGEventSourceButtonState(0, 0))) {
        return Str(g_titles[slot].title);
    }
    if (slot < 0) {
        slot = oldest;
        g_titles[slot].title[0] = 0;
    }
    g_titles[slot].wid = wid;
    g_titles[slot].at = now;

    AXUIElementRef app = AXUIElementCreateApplication(pid);
    CFArrayRef windows = NULL;
    if (app) {
        AXUIElementSetMessagingTimeout(app, 0.2f);
    }
    if (app && AXUIElementCopyAttributeValue(app, CFSTR("AXWindows"), (CFTypeRef *)&windows) ==
               kAXErrorSuccess && windows) {
        CFIndex k, n = CFArrayGetCount(windows);
        for (k = 0; k < n; k++) {
            AXUIElementRef w = CFArrayGetValueAtIndex(windows, k);
            CFTypeRef pos = NULL, size = NULL, title = NULL;
            CGPoint p;
            CGSize s;
            bool same = AXUIElementCopyAttributeValue(w, CFSTR("AXPosition"), &pos) == kAXErrorSuccess &&
                        AXUIElementCopyAttributeValue(w, CFSTR("AXSize"), &size) == kAXErrorSuccess &&
                        AXValueGetValue(pos, kAXValueCGPointType, &p) &&
                        AXValueGetValue(size, kAXValueCGSizeType, &s) &&
                        p.x > r.origin.x - 2 && p.x < r.origin.x + 2 &&
                        p.y > r.origin.y - 2 && p.y < r.origin.y + 2 &&
                        s.width > r.size.width - 2 && s.width < r.size.width + 2 &&
                        s.height > r.size.height - 2 && s.height < r.size.height + 2;
            if (pos) {
                CFRelease(pos);
            }
            if (size) {
                CFRelease(size);
            }
            if (same) {
                if (AXUIElementCopyAttributeValue(w, CFSTR("AXTitle"), &title) == kAXErrorSuccess &&
                    title && CFGetTypeID(title) == CFStringGetTypeID()) {
                    CFStringGetCString(title, g_titles[slot].title, sizeof(g_titles[slot].title),
                                       kCFStringEncodingUTF8);
                }
                if (title) {
                    CFRelease(title);
                }
                break;
            }
        }
        CFRelease(windows);
    }
    if (app) {
        CFRelease(app);
    }
    return Str(g_titles[slot].title);
}

/* The frame of what the window `window` of process `pid` above the apps' windows shows, through
   Accessibility: the menu, dialog or sheet at its middle. Such a window holds its shadow around
   it, where macOS's desktop shows through. False where none answers there, or one larger than
   the window. */
static bool ContentFrame(pid_t pid, CGRect window, CGRect *content)
{
    AXUIElementRef app = AXUIElementCreateApplication(pid);
    AXUIElementRef e = NULL;
    bool found = false;
    int depth;
    if (!app) {
        return false;
    }
    AXUIElementSetMessagingTimeout(app, 0.2f);
    if (AXUIElementCopyElementAtPosition(app, (float)(window.origin.x + window.size.width / 2),
                                         (float)(window.origin.y + window.size.height / 2),
                                         &e) != kAXErrorSuccess) {
        e = NULL;
    }
    /* The element there is a part of the menu or dialog, or the menu or dialog itself. */
    for (depth = 0; e && depth < 8; depth++) {
        CFTypeRef role = NULL;
        char name[32] = {0};
        AXUIElementRef parent = NULL;
        if (AXUIElementCopyAttributeValue(e, CFSTR("AXRole"), &role) == kAXErrorSuccess && role &&
            CFGetTypeID(role) == CFStringGetTypeID()) {
            CFStringGetCString(role, name, sizeof(name), kCFStringEncodingUTF8);
        }
        if (role) {
            CFRelease(role);
        }
        if (!strcmp(name, "AXMenu") || !strcmp(name, "AXWindow") || !strcmp(name, "AXSheet")) {
            CFTypeRef pos = NULL, size = NULL;
            CGPoint p;
            CGSize s;
            found = AXUIElementCopyAttributeValue(e, CFSTR("AXPosition"), &pos) == kAXErrorSuccess &&
                    AXUIElementCopyAttributeValue(e, CFSTR("AXSize"), &size) == kAXErrorSuccess &&
                    AXValueGetValue(pos, kAXValueCGPointType, &p) &&
                    AXValueGetValue(size, kAXValueCGSizeType, &s) && s.width >= 1 && s.height >= 1 &&
                    p.x >= window.origin.x - 2 && p.y >= window.origin.y - 2 &&
                    p.x + s.width <= window.origin.x + window.size.width + 2 &&
                    p.y + s.height <= window.origin.y + window.size.height + 2;
            if (pos) {
                CFRelease(pos);
            }
            if (size) {
                CFRelease(size);
            }
            if (found) {
                content->origin = p;
                content->size = s;
            }
            break;
        }
        if (AXUIElementCopyAttributeValue(e, CFSTR("AXParent"), (CFTypeRef *)&parent) !=
            kAXErrorSuccess) {
            parent = NULL;
        }
        CFRelease(e);
        e = parent;
    }
    if (e) {
        CFRelease(e);
    }
    CFRelease(app);
    return found;
}

/*
 * What macOS's window server knows of a window, through SkyLight, its private framework, with no
 * permission of the person's:
 * - the radii of the window's corners (macOS 26 and later), which Windows rounds its window by;
 * - the part of a window that takes the mouse. A menu, a popover or an alert lies in a window with
 *   room for its shadow around it, where macOS's desktop shows through; the part that takes the
 *   mouse is the menu or alert itself. An app's own window takes it a little beyond its frame, where
 *   it is resized;
 * - the window it belongs to, for a sheet or a popover.
 * The calls are looked up once, by name: a macOS without one of them leaves that part out.
 */
static struct {
    bool looked;
    int (*connection)(void);
    CFTypeRef (*query)(int, CFArrayRef, uint32_t);
    CFTypeRef (*windows)(CFTypeRef);
    bool (*advance)(CFTypeRef);
    CFArrayRef (*radii)(CFTypeRef);
    int (*shape)(int, uint32_t, int, CFTypeRef *);
    int (*bounds)(CFTypeRef, CGRect *);
    int (*cursor_seed)(void);
    uint32_t (*number)(CFTypeRef);
    CGRect (*frame)(CFTypeRef);
    uint32_t (*parent)(CFTypeRef);
    int (*frame_of)(int, uint32_t, CGRect *);
} g_server;

#define EVENT_SHAPE 9

static void LookUpServer(void)
{
    if (g_server.looked) {
        return;
    }
    g_server.looked = true;
    if (!dlopen("/System/Library/PrivateFrameworks/SkyLight.framework/SkyLight", RTLD_NOW)) {
        Log("no SkyLight: windows get no corner radii, menus their frames through Accessibility");
        return;
    }
    g_server.connection = (int (*)(void))dlsym(RTLD_DEFAULT, "SLSMainConnectionID");
    g_server.query = (CFTypeRef (*)(int, CFArrayRef, uint32_t))dlsym(RTLD_DEFAULT, "SLSWindowQueryWindows");
    g_server.windows = (CFTypeRef (*)(CFTypeRef))dlsym(RTLD_DEFAULT, "SLSWindowQueryResultCopyWindows");
    g_server.advance = (bool (*)(CFTypeRef))dlsym(RTLD_DEFAULT, "SLSWindowIteratorAdvance");
    g_server.radii = (CFArrayRef (*)(CFTypeRef))dlsym(RTLD_DEFAULT, "SLSWindowIteratorGetCornerRadii");
    g_server.shape = (int (*)(int, uint32_t, int, CFTypeRef *))dlsym(RTLD_DEFAULT, "SLSCopySpecifiedWindowShape");
    g_server.bounds = (int (*)(CFTypeRef, CGRect *))dlsym(RTLD_DEFAULT, "CGSGetRegionBounds");
    g_server.cursor_seed = (int (*)(void))dlsym(RTLD_DEFAULT, "SLSCurrentCursorSeed");
    if (!g_server.cursor_seed) {
        g_server.cursor_seed = (int (*)(void))dlsym(RTLD_DEFAULT, "CGSCurrentCursorSeed");
    }
    g_server.number = (uint32_t (*)(CFTypeRef))dlsym(RTLD_DEFAULT, "SLSWindowIteratorGetWindowID");
    g_server.frame = (CGRect (*)(CFTypeRef))dlsym(RTLD_DEFAULT, "SLSWindowIteratorGetBounds");
    g_server.parent = (uint32_t (*)(CFTypeRef))dlsym(RTLD_DEFAULT, "SLSWindowIteratorGetParentID");
    g_server.frame_of = (int (*)(int, uint32_t, CGRect *))dlsym(RTLD_DEFAULT, "SLSGetWindowBounds");
    Log("the window server tells corner radii: %s, the parts of windows that take the mouse: %s, "
        "changes of the pointer's look: %s, all windows' frames at once: %s",
        g_server.connection && g_server.query && g_server.windows && g_server.advance && g_server.radii ? "yes" : "no",
        g_server.connection && g_server.shape && g_server.bounds ? "yes" : "no",
        g_server.cursor_seed ? "yes" : "no",
        g_server.connection && g_server.query && g_server.windows && g_server.advance && g_server.number &&
            g_server.frame ? "yes" : "no");
}

/* What the window server said of a window, kept while the window keeps its size: asked again after a second. */
#define SERVER_FACTS 128
static struct {
    CGWindowID wid;
    uint64_t at;
    float w, h;
    bool has_radii, has_part;
    float radii[4];
    CGRect part;       /* in the window's own coordinates */
    uint32_t parent;   /* 0: none */
} g_facts[SERVER_FACTS];

static int FactsOf(CGWindowID wid, CGRect r)
{
    uint64_t now = NowMs();
    int i, slot = -1, oldest = 0;

    for (i = 0; i < SERVER_FACTS; i++) {
        if (g_facts[i].wid == wid) {
            slot = i;
            break;
        }
        if (g_facts[i].at < g_facts[oldest].at) {
            oldest = i;
        }
    }
    if (slot >= 0 && now - g_facts[slot].at < 1000 && g_facts[slot].w == (float)r.size.width &&
        g_facts[slot].h == (float)r.size.height) {
        return slot;
    }
    if (slot < 0) {
        slot = oldest;
    }
    g_facts[slot].wid = wid;
    g_facts[slot].at = now;
    g_facts[slot].w = (float)r.size.width;
    g_facts[slot].h = (float)r.size.height;
    g_facts[slot].has_radii = g_facts[slot].has_part = false;
    g_facts[slot].parent = 0;
    LookUpServer();
    if (g_server.connection && g_server.query && g_server.windows && g_server.advance && g_server.radii) {
        id ids = [Cls("NSArray") arrayWithObject:Num(wid)];
        CFTypeRef q = g_server.query(g_server.connection(), (__bridge CFArrayRef)ids, 0);
        CFTypeRef it = q ? g_server.windows(q) : NULL;
        if (it && g_server.advance(it)) {
            CFArrayRef radii = g_server.radii(it); /* ours to release */
            g_facts[slot].parent = g_server.parent ? g_server.parent(it) : 0;
            if (radii && CFGetTypeID(radii) == CFArrayGetTypeID() && CFArrayGetCount(radii) == 4) {
                for (i = 0; i < 4; i++) {
                    CFNumberRef n = CFArrayGetValueAtIndex(radii, i);
                    double v = 0;
                    if (n && CFGetTypeID(n) == CFNumberGetTypeID()) {
                        CFNumberGetValue(n, kCFNumberDoubleType, &v);
                    }
                    g_facts[slot].radii[i] = v > 0 && v < 1000 ? (float)v : 0;
                }
                g_facts[slot].has_radii = true;
            }
            if (radii) {
                CFRelease(radii);
            }
        }
        if (it) {
            CFRelease(it);
        }
        if (q) {
            CFRelease(q);
        }
    }
    if (g_server.connection && g_server.shape && g_server.bounds) {
        CFTypeRef region = NULL;
        CGRect b = { { 0, 0 }, { 0, 0 } };
        if (g_server.shape(g_server.connection(), wid, EVENT_SHAPE, &region) == 0 && region &&
            g_server.bounds(region, &b) == 0 && b.size.width >= 1 && b.size.height >= 1) {
            g_facts[slot].part = b;
            g_facts[slot].has_part = true;
        }
        if (region) {
            CFRelease(region);
        }
    }
    return slot;
}

/* The part of window @wid at @r that takes the mouse, on the screen, where it is smaller than the
   window: what a window above the apps' shows, without its shadow's room. */
static bool ServerContentFrame(CGWindowID wid, CGRect r, CGRect *content)
{
    int slot = FactsOf(wid, r);
    double x0, y0, x1, y1;

    if (!g_facts[slot].has_part) {
        return false;
    }
    x0 = r.origin.x + g_facts[slot].part.origin.x;
    y0 = r.origin.y + g_facts[slot].part.origin.y;
    x1 = x0 + g_facts[slot].part.size.width;
    y1 = y0 + g_facts[slot].part.size.height;
    if (x0 < r.origin.x) {
        x0 = r.origin.x;
    }
    if (y0 < r.origin.y) {
        y0 = r.origin.y;
    }
    if (x1 > r.origin.x + r.size.width) {
        x1 = r.origin.x + r.size.width;
    }
    if (y1 > r.origin.y + r.size.height) {
        y1 = r.origin.y + r.size.height;
    }
    if (x1 - x0 < 1 || y1 - y0 < 1) {
        return false;
    }
    content->origin.x = x0;
    content->origin.y = y0;
    content->size.width = x1 - x0;
    content->size.height = y1 - y0;
    return true;
}

/* macOS's major version (27), or -1 where it does not tell. */
static int OsMajor(void)
{
    static int major;
    if (!major) {
        char version[32] = "";
        size_t n = sizeof(version) - 1;
        major = sysctlbyname("kern.osproductversion", version, &n, NULL, 0) == 0 ? (int)strtol(version, NULL, 10) : -1;
        if (major <= 0) {
            major = -1;
        }
    }
    return major;
}

/* The radius, in points, of the corners of what a window above the apps' shows inside its shadow's room:
   macOS draws a menu or an alert into its window itself, so the window server has no radius for it.
   Measured in macOS 27.2, whose look came with macOS 26: a menu (kCGPopUpMenuWindowLevel) has 11
   points, an alert (kCGModalPanelWindowLevel) 26. 0 where it is not known: the corners stay square. */
static double OverlayRadius(long long layer)
{
    if (OsMajor() < 26) {
        return 0;
    }
    return layer == 101 ? 11 : layer == 8 ? 26 : 0;
}

/*
 * A window that a person drags, or whose edge they drag, moves at each step of the mouse, and the list below is read
 * ten times a second at most. So while the mouse button is down, and for a moment after a frame or the list last
 * changed, the frames of the windows in the last list are asked for at each round of the loop: at one question for all
 * of them, or, where the window server has no such question, for the few of the app in front. Those that changed go to
 * vMac-M at once, and the list follows.
 */
#define SHOWN 64
#define SHOWN_IN_FRONT 6
static struct { CGWindowID wid; pid_t pid; CGRect whole, shown; } g_shown[SHOWN];
static int g_nshown;
static id g_shown_ids;                  /* their numbers, as the window server takes them */
static uint64_t g_last_move;

static bool Moving(uint64_t now)
{
    return g_coherence && g_nshown &&
           (CGEventSourceButtonState(0, 0) || now - g_last_move < 300 || now - g_last_windows_change < 300);
}

/* Window @i of the last list lies at @r now: noted in @moved where that is new. */
static void Moved(int i, CGRect r, id moved)
{
    CGRect *whole = &g_shown[i].whole, *shown = &g_shown[i].shown;
    bool sized = r.size.width != whole->size.width || r.size.height != whole->size.height;

    if ((!sized && r.origin.x == whole->origin.x && r.origin.y == whole->origin.y) || r.size.width < 1 ||
        r.size.height < 1) {
        return;
    }
    /* What a menu's window shows lies as far from its edges as before. */
    shown->origin.x += r.origin.x - whole->origin.x;
    shown->origin.y += r.origin.y - whole->origin.y;
    shown->size.width += r.size.width - whole->size.width;
    shown->size.height += r.size.height - whole->size.height;
    *whole = r;
    id e = Dict();
    [e setObject:Num((long long)g_shown[i].wid) forKey:@"id"];
    [e setObject:Dbl(shown->origin.x) forKey:@"x"];
    [e setObject:Dbl(shown->origin.y) forKey:@"y"];
    [e setObject:Dbl(shown->size.width) forKey:@"w"];
    [e setObject:Dbl(shown->size.height) forKey:@"h"];
    [e setObject:Dbl(whole->origin.x) forKey:@"wx"];
    [e setObject:Dbl(whole->origin.y) forKey:@"wy"];
    [e setObject:Dbl(whole->size.width) forKey:@"ww"];
    [e setObject:Dbl(whole->size.height) forKey:@"wh"];
    [moved addObject:e];
}

static void CheckMoves(void)
{
    uint64_t now = NowMs();
    int i;

    if (!Moving(now)) {
        return;
    }
    LookUpServer();
    if (!g_server.connection) {
        return;
    }
    @autoreleasepool {
        id moved = Array();
        if (g_server.query && g_server.windows && g_server.advance && g_server.number && g_server.frame) {
            CFTypeRef q = g_server.query(g_server.connection(), (__bridge CFArrayRef)g_shown_ids, 0);
            CFTypeRef it = q ? g_server.windows(q) : NULL;
            while (it && g_server.advance(it)) {
                CGWindowID wid = g_server.number(it);
                for (i = 0; i < g_nshown; i++) {
                    if (g_shown[i].wid == wid) {
                        Moved(i, g_server.frame(it), moved);
                    }
                }
            }
            if (it) {
                CFRelease(it);
            }
            if (q) {
                CFRelease(q);
            }
        } else if (g_server.frame_of) {
            int asked = 0;
            for (i = 0; i < g_nshown && asked < SHOWN_IN_FRONT; i++) {
                CGRect r;
                if (g_shown[i].pid != g_front_pid) {
                    continue;
                }
                asked++;
                if (g_server.frame_of(g_server.connection(), g_shown[i].wid, &r) == 0) {
                    Moved(i, r, moved);
                }
            }
        }
        if ([moved count]) {
            id m = Dict();
            g_last_move = now;
            [m setObject:moved forKey:@"windows"];
            SendJson(MSG_WINDOWS_MOVED, m);
        }
    }
}

/*
 * The Dock and Notification Center each have a clear window as large as the screen, which covers other windows only
 * where it draws: the Dock itself, the banners. The window server has that part as one of the window's shapes, empty
 * while the Dock hides (macOS 27.2.1), so vMac-M knows which windows lie open in macOS. Asked each time: the window
 * stays the same as the part comes and goes. False where the window server does not say.
 */
#define DRAWN_SHAPE 3

static bool DrawnPart(CGWindowID wid, CGRect r, CGRect *drawn)
{
    CFTypeRef region = NULL;
    bool said;

    LookUpServer();
    if (!g_server.connection || !g_server.shape || !g_server.bounds) {
        return false;
    }
    said = g_server.shape(g_server.connection(), wid, DRAWN_SHAPE, &region) == 0 && region &&
           g_server.bounds(region, drawn) == 0;
    if (region) {
        CFRelease(region);
    }
    drawn->origin.x += r.origin.x;
    drawn->origin.y += r.origin.y;
    return said;
}

/* Tells vMac-M where macOS's windows are, front to back, where that changed. */
/* The list of windows is read ten times a second while something happens: for two seconds after
 * it changed, and after the person last used the mouse or the keyboard, which vMac-M passes on.
 * Else twice a second: a window that an app opens on its own shows within half a second. Reading
 * the list takes the agent some milliseconds of an emulated processor each time. */
static void CheckWindows(bool force)
{
    uint64_t now = NowMs();
    bool lively = now - g_last_windows_change < 2000 ||
                  CGEventSourceSecondsSinceLastEventType(0, ~(uint32_t)0) < 2.0;

    if (!g_coherence || (!force && now - g_last_windows < (lively ? 100 : 500))) {
        return;
    }
    g_last_windows = now;
    @autoreleasepool {
        CFArrayRef list = CGWindowListCopyWindowInfo(kCGWindowListOptionOnScreenOnly |
                                                     kCGWindowListExcludeDesktopElements,
                                                     kCGNullWindowID);
        id windows = Array();
        id ids = Array();
        bool trusted = AXIsProcessTrusted();
        CGRect screen = CGDisplayBounds(CGMainDisplayID());
        CFIndex i, n = list ? CFArrayGetCount(list) : 0;
        g_nshown = 0;
        for (i = 0; i < n; i++) {
            CFDictionaryRef w = CFArrayGetValueAtIndex(list, i);
            CFDictionaryRef bounds = CFDictionaryGetValue(w, CFSTR("kCGWindowBounds"));
            CGRect r;
            pid_t pid = (pid_t)DictNumber(w, CFSTR("kCGWindowOwnerPID"));
            if (!bounds || !CGRectMakeWithDictionaryRepresentation(bounds, &r) ||
                r.size.width < 1 || r.size.height < 1) {
                continue;
            }
            if (pid == g_pid) {
                continue; /* the window a drop of the agent's starts in */
            }
            /* A window above the apps' (a menu, an alert, a dialog of the system) holds its shadow,
               over macOS's desktop: vMac-M shows what it holds alone, which the window server
               knows, else Accessibility. The menu bar's levels and the pointer's are left as they
               are. */
            long long layer = (long long)DictNumber(w, CFSTR("kCGWindowLayer"));
            CGWindowID wid = (CGWindowID)DictNumber(w, CFSTR("kCGWindowNumber"));
            CGRect whole = r, inner;
            if (layer > 0 && g_notifications && pid == NotificationCenterPid()) {
                g_nc_window_at = now;
            }
            bool trimmed = false;
            if (layer > 0 && layer < 1000 && layer != 24 && layer != 25) {
                bool found = ServerContentFrame(wid, r, &inner) &&
                             (inner.size.width < r.size.width - 1 || inner.size.height < r.size.height - 1);
                if (!found && trusted) {
                    found = ContentFrame(pid, r, &inner);
                }
                if (found) {
                    trimmed = inner.size.width < r.size.width - 1 || inner.size.height < r.size.height - 1;
                    r = inner;
                }
            }
            id info = AppInfo(pid);
            id e = Dict();
            id title = DictString(w, CFSTR("kCGWindowName"));
            if (![title length] && trusted && layer == 0) {
                title = AXTitleOf(pid, wid, r);
            }
            /* The corners as the window server rounds them: top left, top right, bottom right, bottom left. */
            if (layer >= 0 && layer < 1000 && layer != 24 && layer != 25) {
                int facts = FactsOf(wid, whole);
                if (g_facts[facts].parent) {
                    [e setObject:Num(g_facts[facts].parent) forKey:@"parent"];
                }
                if (g_facts[facts].has_radii && (g_facts[facts].radii[0] > 0 || g_facts[facts].radii[1] > 0 ||
                                                 g_facts[facts].radii[2] > 0 || g_facts[facts].radii[3] > 0)) {
                    id radii = Array();
                    for (int c = 0; c < 4; c++) {
                        [radii addObject:Dbl(g_facts[facts].radii[c])];
                    }
                    [e setObject:radii forKey:@"radii"];
                } else if (trimmed && OverlayRadius(layer) > 0) {
                    /* a menu or an alert, cut out of its window */
                    id radii = Array();
                    for (int c = 0; c < 4; c++) {
                        [radii addObject:Dbl(OverlayRadius(layer))];
                    }
                    [e setObject:radii forKey:@"radii"];
                }
            }
            [e setObject:Num((long long)wid) forKey:@"id"];
            [e setObject:Num(pid) forKey:@"pid"];
            [e setObject:DictString(w, CFSTR("kCGWindowOwnerName")) forKey:@"app"];
            [e setObject:title ? title : @"" forKey:@"title"];
            if ([info objectForKey:@"bundle"]) {
                [e setObject:[info objectForKey:@"bundle"] forKey:@"bundle"];
            }
            [e setObject:Dbl(r.origin.x) forKey:@"x"];
            [e setObject:Dbl(r.origin.y) forKey:@"y"];
            [e setObject:Dbl(r.size.width) forKey:@"w"];
            [e setObject:Dbl(r.size.height) forKey:@"h"];
            if (trimmed) {
                /* the whole window, whose own picture has the shadow too */
                [e setObject:Dbl(whole.origin.x) forKey:@"wx"];
                [e setObject:Dbl(whole.origin.y) forKey:@"wy"];
                [e setObject:Dbl(whole.size.width) forKey:@"ww"];
                [e setObject:Dbl(whole.size.height) forKey:@"wh"];
            }
            if (layer > 0 && layer < 500 && layer != 24 && layer != 25 && !trimmed &&
                r.size.width * r.size.height >= 0.9 * screen.size.width * screen.size.height &&
                DrawnPart(wid, r, &inner)) {
                [e setObject:Dbl(inner.origin.x) forKey:@"dx"];
                [e setObject:Dbl(inner.origin.y) forKey:@"dy"];
                [e setObject:Dbl(inner.size.width) forKey:@"dw"];
                [e setObject:Dbl(inner.size.height) forKey:@"dh"];
            }
            [e setObject:Num((long long)DictNumber(w, CFSTR("kCGWindowLayer"))) forKey:@"layer"];
            [e setObject:Dbl(DictNumber(w, CFSTR("kCGWindowAlpha"))) forKey:@"alpha"];
            [windows addObject:e];
            if (layer >= 0 && layer < 1000 && layer != 24 && layer != 25 && g_nshown < SHOWN) {
                g_shown[g_nshown].wid = wid;
                g_shown[g_nshown].pid = pid;
                g_shown[g_nshown].whole = whole;
                g_shown[g_nshown].shown = r;
                g_nshown++;
                [ids addObject:Num((long long)wid)];
            }
        }
        g_shown_ids = ids;
        if (list) {
            CFRelease(list);
        }
        /* Which app is in front takes Launch Services a while to say: asked each time while
           something happens, else twice a second. */
        if (force || lively || now - g_front_at >= 500) {
            id front = [[Cls("NSWorkspace") sharedWorkspace] frontmostApplication];

            g_front_pid = front ? [front processIdentifier] : 0;
            g_front_at = now;
        }
        id m = Dict();
        [m setObject:windows forKey:@"windows"];
        [m setObject:Num(g_front_pid) forKey:@"front"];
        [m setObject:ScreenInfo() forKey:@"screen"];
        id json = [Cls("NSJSONSerialization") dataWithJSONObject:m
                                                         options:NSJSONWritingSortedKeys
                                                           error:NULL];
        if (!force && g_last_windows_json && json && [json length] == [g_last_windows_json length] &&
            !memcmp([json bytes], [g_last_windows_json bytes], [json length])) {
            return;
        }
        g_last_windows_json = json;
        g_last_windows_change = now;
        [m setObject:Num(++g_windows_seq) forKey:@"seq"];
        SendJson(MSG_WINDOWS, m);
    }
}

/* Sends the pointer's look, where it changed, so Windows shows the same. The window server counts
 * the changes: the look is read where the count moved, asked 25 times a second. Without the count,
 * the look itself is read and compared, which takes several milliseconds of an emulated processor:
 * four times a second then. */
static void CheckCursor(void)
{
    uint64_t now = NowMs();

    if (!g_coherence) {
        return;
    }
    LookUpServer();
    if (now - g_last_cursor < (g_server.cursor_seed ? 40 : 250)) {
        return;
    }
    g_last_cursor = now;
    if (g_server.cursor_seed) {
        int seed = g_server.cursor_seed();

        if (g_cursor_known && seed == g_last_cursor_seed) {
            return;
        }
        g_last_cursor_seed = seed;
    }
    g_cursor_known = true;
    @autoreleasepool {
        id cursor = [Cls("NSCursor") currentSystemCursor];
        id image = [cursor image];
        id tiff = [image TIFFRepresentation];
        if (!tiff) {
            return;
        }
        NSPoint hot = [cursor hotSpot];
        NSUInteger hash = [tiff hash] ^ (NSUInteger)(hot.x * 131 + hot.y * 7919);
        if (hash == g_last_cursor_hash) {
            return;
        }
        g_last_cursor_hash = hash;
        CGImageRef cg = [image CGImageForProposedRect:NULL context:nil hints:nil];
        if (!cg) {
            return;
        }
        id rep = [[Cls("NSBitmapImageRep") alloc] initWithCGImage:cg];
        id png = [rep representationUsingType:NSBitmapImageFileTypePNG
                                   properties:[Cls("NSDictionary") dictionary]];
        NSSize size = [image size];
        id m = Dict();
        [m setObject:Dbl(hot.x) forKey:@"hotX"];
        [m setObject:Dbl(hot.y) forKey:@"hotY"];
        [m setObject:Dbl(size.width) forKey:@"w"];
        [m setObject:Dbl(size.height) forKey:@"h"];
        const void *parts[1] = { [png bytes] };
        size_t lens[1] = { [png length] };
        Send(MSG_CURSOR, m, parts, lens, png ? 1 : 0);
    }
}

static void SendIconOfApp(id name);

static void SendIcon(Message *m)
{
    @autoreleasepool {
        pid_t pid = (pid_t)[[m->json objectForKey:@"pid"] longLongValue];
        id name = [m->json objectForKey:@"name"];
        if ([name length]) {
            SendIconOfApp(name);
            return;
        }
        id app = [Cls("NSRunningApplication") runningApplicationWithProcessIdentifier:pid];
        id icon = [app icon];
        NSRect rect = { { 0, 0 }, { 256, 256 } };
        CGImageRef cg = icon ? [icon CGImageForProposedRect:&rect context:nil hints:nil] : NULL;
        id png = nil;
        if (cg) {
            id rep = [[Cls("NSBitmapImageRep") alloc] initWithCGImage:cg];
            png = [rep representationUsingType:NSBitmapImageFileTypePNG
                                    properties:[Cls("NSDictionary") dictionary]];
        }
        id r = Dict();
        [r setObject:Num(pid) forKey:@"pid"];
        if ([app bundleIdentifier]) {
            [r setObject:[app bundleIdentifier] forKey:@"bundle"];
        }
        const void *parts[1] = { [png bytes] };
        size_t lens[1] = { [png length] };
        Send(MSG_ICON, r, parts, lens, png ? 1 : 0);
    }
}

/* The Accessibility element of window @wid of @pid: the one at its place and of its size. */
static AXUIElementRef FindAXWindow(pid_t pid, CGWindowID wid)
{
    CFArrayRef list = CGWindowListCopyWindowInfo(kCGWindowListOptionOnScreenOnly, kCGNullWindowID);
    CGRect target = { { 0, 0 }, { 0, 0 } };
    bool found = false;
    CFIndex i, n = list ? CFArrayGetCount(list) : 0;
    AXUIElementRef match = NULL;

    for (i = 0; i < n && !found; i++) {
        CFDictionaryRef w = CFArrayGetValueAtIndex(list, i);
        if ((CGWindowID)DictNumber(w, CFSTR("kCGWindowNumber")) == wid) {
            CFDictionaryRef b = CFDictionaryGetValue(w, CFSTR("kCGWindowBounds"));
            found = b && CGRectMakeWithDictionaryRepresentation(b, &target);
        }
    }
    if (list) {
        CFRelease(list);
    }
    if (!found || !AXIsProcessTrusted()) {
        return NULL;
    }
    AXUIElementRef app = AXUIElementCreateApplication(pid);
    CFArrayRef windows = NULL;
    if (app && AXUIElementCopyAttributeValue(app, CFSTR("AXWindows"), (CFTypeRef *)&windows) ==
               kAXErrorSuccess && windows) {
        n = CFArrayGetCount(windows);
        for (i = 0; i < n && !match; i++) {
            AXUIElementRef w = CFArrayGetValueAtIndex(windows, i);
            CFTypeRef pos = NULL, size = NULL;
            CGPoint p;
            CGSize s;
            if (AXUIElementCopyAttributeValue(w, CFSTR("AXPosition"), &pos) == kAXErrorSuccess &&
                AXUIElementCopyAttributeValue(w, CFSTR("AXSize"), &size) == kAXErrorSuccess &&
                AXValueGetValue(pos, kAXValueCGPointType, &p) &&
                AXValueGetValue(size, kAXValueCGSizeType, &s) &&
                p.x > target.origin.x - 2 && p.x < target.origin.x + 2 &&
                p.y > target.origin.y - 2 && p.y < target.origin.y + 2 &&
                s.width > target.size.width - 2 && s.width < target.size.width + 2 &&
                s.height > target.size.height - 2 && s.height < target.size.height + 2) {
                match = CFRetain(w);
            }
            if (pos) {
                CFRelease(pos);
            }
            if (size) {
                CFRelease(size);
            }
        }
        CFRelease(windows);
    }
    if (app) {
        CFRelease(app);
    }
    return match;
}

static void Activate(Message *m)
{
    @autoreleasepool {
        pid_t pid = (pid_t)[[m->json objectForKey:@"pid"] longLongValue];
        CGWindowID wid = (CGWindowID)[[m->json objectForKey:@"id"] longLongValue];
        id app = [Cls("NSRunningApplication") runningApplicationWithProcessIdentifier:pid];
        if (!app) {
            return;
        }
        if ([app isHidden]) {
            [app unhide];
        }
        [app activateWithOptions:NSApplicationActivateIgnoringOtherApps];
        AXUIElementRef w = wid ? FindAXWindow(pid, wid) : NULL;
        if (w) {
            AXUIElementSetAttributeValue(w, CFSTR("AXMain"), kCFBooleanTrue);
            AXUIElementPerformAction(w, CFSTR("AXRaise"));
            CFRelease(w);
        }
        CheckWindows(true);
    }
}

static void WindowAction(Message *m)
{
    @autoreleasepool {
        pid_t pid = (pid_t)[[m->json objectForKey:@"pid"] longLongValue];
        CGWindowID wid = (CGWindowID)[[m->json objectForKey:@"id"] longLongValue];
        AXUIElementRef w = FindAXWindow(pid, wid);
        if (!w) {
            Report("macOS does not let vMac-M act on its windows: allow it in System Settings "
                   "> Privacy & Security > Accessibility");
            return;
        }
        if (m->type == MSG_CLOSE) {
            CFTypeRef button = NULL;
            if (AXUIElementCopyAttributeValue(w, CFSTR("AXCloseButton"), &button) ==
                kAXErrorSuccess && button) {
                AXUIElementPerformAction(button, CFSTR("AXPress"));
                CFRelease(button);
            }
        } else if (m->type == MSG_MINIMIZE) {
            AXUIElementSetAttributeValue(w, CFSTR("AXMinimized"), kCFBooleanTrue);
        } else if (m->type == MSG_FRAME) {
            CGPoint p = { [[m->json objectForKey:@"x"] doubleValue],
                          [[m->json objectForKey:@"y"] doubleValue] };
            CGSize s = { [[m->json objectForKey:@"w"] doubleValue],
                         [[m->json objectForKey:@"h"] doubleValue] };
            AXValueRef pv = AXValueCreate(kAXValueCGPointType, &p);
            AXValueRef sv = AXValueCreate(kAXValueCGSizeType, &s);
            if (pv) {
                AXUIElementSetAttributeValue(w, CFSTR("AXPosition"), pv);
                CFRelease(pv);
            }
            if (sv && s.width > 0 && s.height > 0) {
                AXUIElementSetAttributeValue(w, CFSTR("AXSize"), sv);
            }
            if (sv) {
                CFRelease(sv);
            }
        }
        CFRelease(w);
        CheckWindows(true);
    }
}

static void QuitApp(Message *m)
{
    @autoreleasepool {
        pid_t pid = (pid_t)[[m->json objectForKey:@"pid"] longLongValue];
        id app = [Cls("NSRunningApplication") runningApplicationWithProcessIdentifier:pid];
        [app terminate];
    }
}

static void OpenUrl(Message *m)
{
    @autoreleasepool {
        id text = [m->json objectForKey:@"url"];
        id url = text ? [Cls("NSURL") URLWithString:text] : nil;
        if (!url || ![[Cls("NSWorkspace") sharedWorkspace] openURL:url]) {
            Report("macOS cannot open %s", CStr(text));
        }
    }
}

/* ------------------------------------------------------------------- pictures of single windows */

/*
 * vMac-M Windows (windows.c), an app of its own that the person lets record the screen, takes the
 * pictures. The agent tells it which windows Windows shows, each with the name of its surface there,
 * and tells vMac-M what it answers. launchd starts it at the first message, and anew where it ended.
 * macOS looks at the permission as a program begins: while it is missing, the agent lets the program
 * go and asks again, every ten seconds for ten minutes after vMac-M asked macOS for it, else every
 * minute.
 */
static xpc_ref g_pictures;              /* the connection; NULL while Windows shows no window by its own picture */
static id g_picture_list;               /* vMac-M's list: each window's id and surface */
static dispatch_queue_ref g_pictures_queue;
static pthread_mutex_t g_pictures_lock;
/* What it says of windows, by their surfaces' names: it got no picture of them; they are opaque all over; or not. */
static const char *const g_picture_kinds[3] = { "failed", "solid", "clear" };
/* What came on the connection, until the loop takes it: under the lock. */
static struct {
    bool came, able, allowed;
    uint64_t names[3][64];
    size_t n[3];
    xpc_ref ended;                      /* the connection that ended last */
} g_pictures_said;
static uint64_t g_pictures_again;       /* when to ask anew; 0: not */
static uint64_t g_pictures_watch_until;

static uint64_t HexNumber(const char *s)
{
    uint64_t v = 0;
    for (; *s; s++) {
        int d = *s >= '0' && *s <= '9' ? *s - '0' : *s >= 'a' && *s <= 'f' ? *s - 'a' + 10 : -1;
        if (d < 0) {
            return 0;
        }
        v = v << 4 | (uint64_t)d;
    }
    return v;
}

static void PicturesEnd(void)
{
    if (g_pictures) {
        xpc_connection_cancel(g_pictures);
        xpc_release(g_pictures);
        g_pictures = NULL;
    }
}

/* What vMac-M Windows said on the connection @from, on its queue: kept for the loop. */
static void PicturesSaid(xpc_ref from, xpc_ref event)
{
    bool said = xpc_get_type(event) == &_xpc_type_dictionary;
    size_t i, k;

    pthread_mutex_lock(&g_pictures_lock);
    if (said) {
        g_pictures_said.came = true;
        g_pictures_said.able = xpc_dictionary_get_bool(event, "able");
        g_pictures_said.allowed = xpc_dictionary_get_bool(event, "allowed");
        for (k = 0; k < 3; k++) {
            xpc_ref list = xpc_dictionary_get_value(event, g_picture_kinds[k]);
            size_t n = list ? xpc_array_get_count(list) : 0;
            for (i = 0; i < n && g_pictures_said.n[k] < 64; i++) {
                g_pictures_said.names[k][g_pictures_said.n[k]++] = xpc_array_get_uint64(list, i);
            }
        }
    } else {
        g_pictures_said.ended = from; /* it ended, or the agent let it go */
    }
    pthread_mutex_unlock(&g_pictures_lock);
}

/* Tells vMac-M Windows the windows, over a connection made where there is none; with @ask, it has
 * macOS ask the person. */
static void PicturesSend(bool ask)
{
    xpc_ref m, list;
    NSUInteger i, n = [g_picture_list count];

    if (!g_pictures) {
        if (!g_pictures_queue) {
            g_pictures_queue = dispatch_queue_create("com.vmac-m.agent.pictures", NULL);
        }
        /* An earlier connection's end is not this one's, which may take its address. */
        pthread_mutex_lock(&g_pictures_lock);
        g_pictures_said.ended = NULL;
        pthread_mutex_unlock(&g_pictures_lock);
        g_pictures = xpc_connection_create_mach_service("com.vmac-m.windows", g_pictures_queue, 0);
        if (!g_pictures) {
            return;
        }
        xpc_ref made = g_pictures;
        xpc_connection_set_event_handler(made, ^(xpc_ref event) { PicturesSaid(made, event); });
        xpc_connection_resume(g_pictures);
    }
    m = xpc_dictionary_create(NULL, NULL, 0);
    list = xpc_array_create(NULL, 0);
    for (i = 0; i < n; i++) {
        id w = [g_picture_list objectAtIndex:i];
        uint64_t name = HexNumber(CStr([w objectForKey:@"surface"]));
        /* Windows draws the window from the screen's picture now: no other is taken of it. */
        uint64_t rests = [[w objectForKey:@"rests"] boolValue] ? 1ull << 32 : 0;
        if (name) {
            xpc_array_set_uint64(list, XPC_ARRAY_APPEND,
                                 (uint32_t)[[w objectForKey:@"id"] longLongValue] | rests);
            xpc_array_set_uint64(list, XPC_ARRAY_APPEND, name);
        }
    }
    xpc_dictionary_set_value(m, "windows", list);
    xpc_dictionary_set_bool(m, "tell", true);
    xpc_dictionary_set_bool(m, "ask", ask);
    xpc_connection_send_message(g_pictures, m);
    xpc_release(list);
    xpc_release(m);
}

/* vMac-M's word on the windows it has surfaces for; with "on" false, it shows none by its own
 * picture any more. */
static void WindowPictures(Message *m)
{
    id list = [m->json objectForKey:@"windows"];

    g_pictures_again = 0;
    if (![[m->json objectForKey:@"on"] boolValue]) {
        g_picture_list = nil;
        PicturesEnd();
        return;
    }
    g_picture_list = [list isKindOfClass:Cls("NSArray")] ? list : nil;
    PicturesSend(false);
}

/* Passes on what vMac-M Windows said, and starts it anew where it ended or lacks the permission. */
static void CheckPictures(void)
{
    uint64_t now = NowMs();
    bool came, lost;
    id said = nil;

    if (!g_pictures && !g_pictures_again) {
        return;
    }
    pthread_mutex_lock(&g_pictures_lock);
    came = g_pictures_said.came;
    lost = g_pictures && g_pictures_said.ended == g_pictures;
    if (came) {
        size_t i, k;
        char name[17];
        said = Dict();
        [said setObject:Bool(g_pictures_said.able) forKey:@"able"];
        [said setObject:Bool(g_pictures_said.allowed) forKey:@"allowed"];
        for (k = 0; k < 3; k++) {
            id names = Array();
            for (i = 0; i < g_pictures_said.n[k]; i++) {
                snprintf(name, sizeof(name), "%016llx", (unsigned long long)g_pictures_said.names[k][i]);
                [names addObject:Str(name)];
            }
            g_pictures_said.n[k] = 0;
            if ([names count]) {
                [said setObject:names forKey:Str(g_picture_kinds[k])];
            }
        }
        if (g_pictures_said.able && !g_pictures_said.allowed) {
            g_pictures_again = now + (now < g_pictures_watch_until ? 10000 : 60000);
        }
    }
    g_pictures_said.came = false;
    g_pictures_said.ended = NULL;
    pthread_mutex_unlock(&g_pictures_lock);
    if (said) {
        SendJson(MSG_WINDOW_PICTURES, said);
    }
    if (lost) {
        /* It ended by itself: with the next message launchd starts it, in a moment. */
        PicturesEnd();
        g_pictures_again = now + 2000;
    }
    if (g_pictures_again && now >= g_pictures_again) {
        if (g_pictures) {
            /* The program ends once the agent let it go; the one launchd starts next has the
               permission, if it is there by then. */
            PicturesEnd();
            g_pictures_again = now + 3000;
            return;
        }
        g_pictures_again = 0;
        PicturesSend(false);
    }
}

#define TRANSFER_ROOT "/Library/Application Support/vMac-M/Transfer"
static pid_t g_volumes_pid;             /* /bin/ls, at whose read of a shared folder macOS asks the person */

static void Permissions(Message *m)
{
    @autoreleasepool {
        id ask = [m->json objectForKey:@"request"];
        NSUInteger i, n = [ask count];
        for (i = 0; i < n; i++) {
            const char *what = CStr([ask objectAtIndex:i]);
            if (!strcmp(what, "screenRecording")) {
                CGRequestScreenCaptureAccess();
            } else if (!strcmp(what, "accessibility")) {
                id options = Dict();
                [options setObject:Bool(true) forKey:@"AXTrustedCheckOptionPrompt"];
                AXIsProcessTrustedWithOptions((__bridge CFDictionaryRef)options);
                /* The person allows it in System Settings now: see CheckTrust(). */
                g_trust_watch_until = NowMs() + 10 * 60 * 1000;
            } else if (!strcmp(what, "windowPictures")) {
                /* macOS asks the person for vMac-M Windows, once, and lists it in System Settings. */
                PicturesSend(true);
                g_pictures_watch_until = NowMs() + 10 * 60 * 1000;
            } else if (!strcmp(what, "sharedFolders") && g_volumes_pid <= 0) {
                /* macOS asks once a program reads a folder Windows shares: one beside the agent
                   does, so the agent waits for no answer (see the drops from Windows). */
                char *args[] = { "/bin/ls", TRANSFER_ROOT, NULL };
                if (posix_spawn(&g_volumes_pid, "/bin/ls", NULL, NULL, args, *_NSGetEnviron()) != 0) {
                    g_volumes_pid = 0;
                }
            }
        }
        SendHello();
    }
}

/* --------------------------------------------------------------------------------- Docker */

static char g_docker_host[256];

/* Points Docker's command line at the Docker of Windows: its context vmac-m, the current one
 * where none is. */
static void SetDockerContext(const char *host)
{
    @autoreleasepool {
        static const char name[] = "vmac-m";
        unsigned char digest[CC_SHA256_DIGEST_LENGTH];
        char hex[CC_SHA256_DIGEST_LENGTH * 2 + 1], dir[1400], path[1500];
        int i;

        if (!strcmp(host, g_docker_host)) {
            return;
        }
        snprintf(g_docker_host, sizeof(g_docker_host), "%s", host);
        CC_SHA256(name, sizeof(name) - 1, digest);
        for (i = 0; i < CC_SHA256_DIGEST_LENGTH; i++) {
            snprintf(hex + i * 2, 3, "%02x", digest[i]);
        }
        snprintf(dir, sizeof(dir), "%s/.docker/contexts/meta/%s", g_home, hex);
        [[Cls("NSFileManager") defaultManager] createDirectoryAtPath:Str(dir)
            withIntermediateDirectories:YES attributes:nil error:NULL];
        id endpoint = Dict();
        [endpoint setObject:Str(host) forKey:@"Host"];
        [endpoint setObject:Bool(false) forKey:@"SkipTLSVerify"];
        id endpoints = Dict();
        [endpoints setObject:endpoint forKey:@"docker"];
        id metadata = Dict();
        [metadata setObject:@"The Docker of Windows, through vMac-M" forKey:@"Description"];
        id meta = Dict();
        [meta setObject:Str(name) forKey:@"Name"];
        [meta setObject:metadata forKey:@"Metadata"];
        [meta setObject:endpoints forKey:@"Endpoints"];
        snprintf(path, sizeof(path), "%s/meta.json", dir);
        [[Cls("NSJSONSerialization") dataWithJSONObject:meta options:0 error:NULL]
            writeToFile:Str(path) atomically:YES];

        snprintf(path, sizeof(path), "%s/.docker/config.json", g_home);
        id data = [Cls("NSData") dataWithContentsOfFile:Str(path)];
        id config = data ? [Cls("NSJSONSerialization") JSONObjectWithData:data options:1 /*mutable*/
                                                                     error:NULL] : nil;
        if (!config) {
            config = Dict();
        }
        if (![config objectForKey:@"currentContext"]) {
            [config setObject:Str(name) forKey:@"currentContext"];
            [[Cls("NSJSONSerialization") dataWithJSONObject:config options:1 /*pretty*/ error:NULL]
                writeToFile:Str(path) atomically:YES];
        }
        Log("Docker's context %s is %s", name, host);
    }
}

/* ---------------------------------------------------------------------- the scroll direction */

/* Windows turns its wheel and touchpad into the scrolling its user chose, and macOS's natural
 * scrolling, on from the start, turned it round once more: a wheel turned down scrolled up. For
 * each user who never chose a direction in macOS, the agent sets Windows' direction once, as System
 * Settings sets it, at once. A choice made in System Settings stays. */
static void SetScrollDirection(void)
{
    static const char framework[] =
        "/System/Library/PrivateFrameworks/PreferencePanesSupport.framework/PreferencePanesSupport";
    CFStringRef key = CFSTR("com.apple.swipescrolldirection");
    CFTypeRef chosen = CFPreferencesCopyAppValue(key, kCFPreferencesAnyApplication);
    void *lib;
    void (*set)(bool) = NULL;

    if (chosen) {
        CFRelease(chosen);
        return;
    }
    lib = dlopen(framework, RTLD_NOW);
    if (lib) {
        set = (void (*)(bool))dlsym(lib, "setSwipeScrollDirection");
    }
    if (set) {
        set(false);
    }
    CFPreferencesSetAppValue(key, kCFBooleanFalse, kCFPreferencesAnyApplication);
    CFPreferencesAppSynchronize(kCFPreferencesAnyApplication);
    Log("%s", set ? "natural scrolling off: the wheel scrolls as on Windows"
                  : "natural scrolling off from the next login: the wheel scrolls as on Windows");
}

/* ---------------------------------------------------------------------- the notifications */

/*
 * macOS's notifications, for Windows to show as its own. Notification Center draws them in a
 * window over the whole screen, which Coherence leaves in macOS, so a person in Coherence would
 * never see one. Its Accessibility tree names each: a group of the subrole
 * AXNotificationCenterAlert or AXNotificationCenterBanner, whose identifier is the notification's
 * own, with its texts ("title", "subtitle", "body") below it and its actions on it: AXPress opens
 * it, and the others carry names, "Show Details" first, an app's own after it, "Close" last. The
 * group's description begins with the app's name. (Read on macOS 27.2.) The window is on the
 * screen only while a notification shows: the tree is read while it is, twice a second.
 */
static uint64_t g_last_notifications;
static id g_last_notifications_json;
static bool g_notifications_shown;      /* the last list sent held one */
static AXUIElementRef g_nc_list;        /* the group that holds them, kept between readings */

static id AXCopy(AXUIElementRef e, CFStringRef attr)
{
    CFTypeRef v = NULL;
    if (AXUIElementCopyAttributeValue(e, attr, &v) != kAXErrorSuccess) {
        return nil;
    }
    return (__bridge_transfer id)v;
}

static id AXText(AXUIElementRef e, CFStringRef attr)
{
    id v = AXCopy(e, attr);
    return v && CFGetTypeID((__bridge CFTypeRef)v) == CFStringGetTypeID() ? v : nil;
}

static id AXList(AXUIElementRef e, CFStringRef attr)
{
    id v = AXCopy(e, attr);
    return v && CFGetTypeID((__bridge CFTypeRef)v) == CFArrayGetTypeID() ? v : nil;
}

/* The group that holds the notifications, at most @depth levels below @e; the caller releases it. */
static AXUIElementRef CopyNotificationList(AXUIElementRef e, int depth)
{
    id children;
    NSUInteger i, n;

    if ([AXText(e, CFSTR("AXIdentifier")) isEqualToString:@"AXNotificationListItems"]) {
        return CFRetain(e);
    }
    if (depth <= 0) {
        return NULL;
    }
    children = AXList(e, CFSTR("AXChildren"));
    n = [children count];
    for (i = 0; i < n && i < 12; i++) {
        AXUIElementRef found =
            CopyNotificationList((__bridge AXUIElementRef)[children objectAtIndex:i], depth - 1);
        if (found) {
            return found;
        }
    }
    return NULL;
}

/* The notifications on the screen, as Accessibility elements; nil where there are none. */
static id NotificationElements(void)
{
    id items = g_nc_list ? AXList(g_nc_list, CFSTR("AXChildren")) : nil;
    if (!items) {
        pid_t pid = NotificationCenterPid();
        AXUIElementRef app = pid ? AXUIElementCreateApplication(pid) : NULL;
        id windows;
        NSUInteger i, n;

        if (g_nc_list) {
            CFRelease(g_nc_list);
            g_nc_list = NULL;
        }
        if (!app) {
            return nil;
        }
        AXUIElementSetMessagingTimeout(app, 0.5f);
        /* Its windows alone: its menus, which are the app's children too, hold no notification. */
        windows = AXList(app, CFSTR("AXWindows"));
        n = [windows count];
        for (i = 0; i < n && !g_nc_list; i++) {
            g_nc_list = CopyNotificationList((__bridge AXUIElementRef)[windows objectAtIndex:i], 5);
        }
        CFRelease(app);
        items = g_nc_list ? AXList(g_nc_list, CFSTR("AXChildren")) : nil;
    }
    return items;
}

/* The names an element's own actions carry, in their order: "Show Details", ..., "Close". */
static id ActionLabels(AXUIElementRef e, id names_out)
{
    CFArrayRef names = NULL;
    id labels = Array();
    if (AXUIElementCopyActionNames(e, &names) == kAXErrorSuccess && names) {
        id list = (__bridge_transfer id)names;
        NSUInteger i, n = [list count];
        for (i = 0; i < n; i++) {
            /* Such an action's name is "Name:Close", a line break, and what AppKit knows of it. */
            id name = [list objectAtIndex:i];
            if ([name hasPrefix:@"Name:"]) {
                NSRange end = [name rangeOfString:@"\n"];
                id label = [name substringFromIndex:5];
                if (end.location != NSNotFound && end.location >= 5) {
                    label = [label substringToIndex:end.location - 5];
                }
                [labels addObject:label];
                [names_out addObject:name];
            }
        }
    }
    return labels;
}

static void CheckNotifications(void)
{
    uint64_t now = NowMs();
    bool window_there;

    if (!g_notifications || now - g_last_notifications < 500) {
        return;
    }
    g_last_notifications = now;
    if (!AXIsProcessTrusted()) {
        return;
    }
    if (!g_coherence) {
        /* Nobody reads the list of windows: whether Notification Center's is there, asked here. */
        CFArrayRef list = CGWindowListCopyWindowInfo(kCGWindowListOptionOnScreenOnly, kCGNullWindowID);
        CFIndex i, n = list ? CFArrayGetCount(list) : 0;
        pid_t nc = NotificationCenterPid();
        for (i = 0; i < n; i++) {
            CFDictionaryRef w = CFArrayGetValueAtIndex(list, i);
            if ((pid_t)DictNumber(w, CFSTR("kCGWindowOwnerPID")) == nc &&
                DictNumber(w, CFSTR("kCGWindowLayer")) > 0) {
                g_nc_window_at = now;
                break;
            }
        }
        if (list) {
            CFRelease(list);
        }
    }
    window_there = now - g_nc_window_at < 1500;
    if (!window_there && !g_notifications_shown) {
        return;
    }
    @autoreleasepool {
        id elements = window_there ? NotificationElements() : nil;
        id items = Array();
        NSUInteger i, n = [elements count];
        for (i = 0; i < n && i < 32; i++) {
            AXUIElementRef e = (__bridge AXUIElementRef)[elements objectAtIndex:i];
            id subrole = AXText(e, CFSTR("AXSubrole"));
            id ident = AXText(e, CFSTR("AXIdentifier"));
            id description, texts, item, title = nil, app = @"";
            NSUInteger k, t;
            if (![subrole hasPrefix:@"AXNotificationCenter"] || ![ident length]) {
                continue;
            }
            item = Dict();
            [item setObject:ident forKey:@"id"];
            [item setObject:[subrole substringFromIndex:20] forKey:@"kind"];
            texts = AXList(e, CFSTR("AXChildren"));
            t = [texts count];
            for (k = 0; k < t && k < 16; k++) {
                AXUIElementRef c = (__bridge AXUIElementRef)[texts objectAtIndex:k];
                id key = AXText(c, CFSTR("AXIdentifier"));
                id value = AXText(c, CFSTR("AXValue"));
                if ([value length] && ([key isEqualToString:@"title"] || [key isEqualToString:@"subtitle"] ||
                                       [key isEqualToString:@"body"])) {
                    [item setObject:value forKey:key];
                    if ([key isEqualToString:@"title"]) {
                        title = value;
                    }
                }
            }
            /* "Mail, A subject, The first words": the app's name is what stands before the title. */
            description = AXText(e, CFSTR("AXDescription"));
            if ([description length]) {
                NSRange at = { NSNotFound, 0 };
                id comma = @", ";
                if ([title length]) {
                    at = [description rangeOfString:[comma stringByAppendingString:title]];
                }
                if (at.location == NSNotFound && !([title length] && [description hasPrefix:title])) {
                    at = [description rangeOfString:@", "];
                }
                /* One of macOS's own, such as its question whether an app may notify, begins with its title: no app's. */
                app = at.location == NSNotFound ? @"" : [description substringToIndex:at.location];
                if (![item objectForKey:@"title"] && ![item objectForKey:@"body"]) {
                    /* a notification with no texts of its own below it: what it says of itself */
                    [item setObject:description forKey:@"body"];
                }
            }
            [item setObject:app forKey:@"app"];
            [item setObject:ActionLabels(e, Array()) forKey:@"actions"];
            [items addObject:item];
        }
        id m = Dict();
        [m setObject:items forKey:@"items"];
        id json = [Cls("NSJSONSerialization") dataWithJSONObject:m options:NSJSONWritingSortedKeys error:NULL];
        if (g_last_notifications_json && json && [json length] == [g_last_notifications_json length] &&
            !memcmp([json bytes], [g_last_notifications_json bytes], [json length])) {
            return;
        }
        g_last_notifications_json = json;
        g_notifications_shown = [items count] > 0;
        SendJson(MSG_NOTIFICATIONS, m);
    }
}

/*
 * What a person did with Windows' copy of a notification: "press" opens it, as a click on it in
 * macOS does; "close" takes it off the screen; a number is one of its own actions, counted as the
 * list of them was sent. One that left the screen meanwhile is opened by bringing its app to the
 * front.
 */
static void NotificationAction(Message *m)
{
    @autoreleasepool {
        id ident = [m->json objectForKey:@"id"];
        id action = [m->json objectForKey:@"action"];
        id app = [m->json objectForKey:@"app"];
        id elements = AXIsProcessTrusted() ? NotificationElements() : nil;
        NSUInteger i, n = [elements count];

        for (i = 0; i < n; i++) {
            AXUIElementRef e = (__bridge AXUIElementRef)[elements objectAtIndex:i];
            id names = Array();
            id labels;
            if (![AXText(e, CFSTR("AXIdentifier")) isEqual:ident]) {
                continue;
            }
            labels = ActionLabels(e, names);
            if ([action isEqualToString:@"press"]) {
                AXUIElementPerformAction(e, CFSTR("AXPress"));
            } else if ([action isEqualToString:@"close"]) {
                if ([names count]) {
                    AXUIElementPerformAction(e, (__bridge CFStringRef)[names objectAtIndex:[names count] - 1]);
                }
            } else {
                NSUInteger index = (NSUInteger)[action longLongValue];
                if (index < [labels count]) {
                    AXUIElementPerformAction(e, (__bridge CFStringRef)[names objectAtIndex:index]);
                }
            }
            g_last_notifications = 0;
            return;
        }
        if ([action isEqualToString:@"press"] && [app length]) {
            [[Cls("NSWorkspace") sharedWorkspace] launchApplication:app];
        }
    }
}

static void SendIconOfApp(id name)
{
    @autoreleasepool {
        id workspace = [Cls("NSWorkspace") sharedWorkspace];
        id path = [workspace fullPathForApplication:name];
        id icon = path ? [workspace iconForFile:path] : nil;
        NSRect rect = { { 0, 0 }, { 256, 256 } };
        CGImageRef cg = icon ? [icon CGImageForProposedRect:&rect context:nil hints:nil] : NULL;
        id png = nil;
        id r = Dict();
        if (cg) {
            id rep = [[Cls("NSBitmapImageRep") alloc] initWithCGImage:cg];
            png = [rep representationUsingType:NSBitmapImageFileTypePNG
                                    properties:[Cls("NSDictionary") dictionary]];
        }
        [r setObject:name forKey:@"name"];
        const void *parts[1] = { [png bytes] };
        size_t lens[1] = { [png length] };
        Send(MSG_ICON, r, parts, lens, png ? 1 : 0);
    }
}

/* ---------------------------------------------------------------------------------- copies */

/*
 * Files on their way between Windows and macOS by drag and drop are copied on a thread beside the
 * agent's work, in pieces of a megabyte: /bin/cp took the same 700 MB from a shared folder to the
 * Mac's disk at a twelfth of the speed of plain reads and writes (macOS 27.2: 143 MB/s against
 * 1.7 GB/s with the file known to macOS already; a first read of a shared folder gives about
 * 85 MB/s). The thread counts what it copied for vMac-M's note, and ends at a word. macOS asks
 * the person before a program first reads a folder Windows shares, or the Desktop and Documents
 * folders: the thread waits for that answer, not the agent, which goes on telling vMac-M of the
 * windows meanwhile, the one with macOS's question among them.
 */
typedef struct CopyJob {
    int n;
    char **from, **to;          /* what is copied, and to where */
    char *probe;                /* read first, where one is named: macOS allows it, asks, or does not */
    char *made;                 /* the folder the copies lie in, which goes with a job given up */
    volatile long long bytes;   /* copied so far */
    volatile int cancel;
    volatile int denied;        /* macOS did not allow a read or a write */
    int state;                  /* 0: it runs; 1: done; 2: failed; 3: macOS did not allow it. Under g_copy_lock. */
    int orphan;                 /* nobody waits for it any more: the thread clears up. Under g_copy_lock. */
} CopyJob;

static pthread_mutex_t g_copy_lock;

static void FreeJob(CopyJob *j)
{
    int i;
    for (i = 0; i < j->n; i++) {
        free(j->from[i]);
        free(j->to[i]);
    }
    free(j->from);
    free(j->to);
    free(j->probe);
    free(j->made);
    free(j);
}

static bool Denied(void)
{
    return errno == EPERM || errno == EACCES;
}

static bool CopyFile(CopyJob *j, const char *from, const char *to, const struct stat_ *st)
{
    enum { PIECE = 1 << 20 };
    char *buffer = malloc(PIECE);
    int in = open(from, O_RDONLY | O_CLOEXEC), out = -1;
    bool ok = false;

    if (in < 0 && Denied()) {
        j->denied = 1;
    }
    if (buffer && in >= 0) {
        out = open(to, O_WRONLY | O_CREAT | O_EXCL | O_CLOEXEC, 0644);
        if (out < 0 && Denied()) {
            j->denied = 1;
        }
    }
    if (out >= 0) {
        ok = true;
        while (ok && !j->cancel) {
            ssize_t n = read(in, buffer, PIECE), done = 0;
            if (n == 0) {
                break;
            }
            if (n < 0) {
                if (errno == EINTR) {
                    continue;
                }
                if (Denied()) {
                    j->denied = 1;
                }
                ok = false;
                break;
            }
            while (done < n) {
                ssize_t w = write(out, buffer + done, (size_t)(n - done));
                if (w < 0) {
                    if (errno == EINTR) {
                        continue;
                    }
                    ok = false;
                    break;
                }
                done += w;
            }
            j->bytes += done;
        }
        if (j->cancel) {
            ok = false;
        }
        /* The copy keeps the file's time; the person can always read and change it. */
        {
            struct timeval times[2];
            times[0].tv_sec = st->st_atimespec.tv_sec;
            times[0].tv_usec = 0;
            times[1].tv_sec = st->st_mtimespec.tv_sec;
            times[1].tv_usec = (int)(st->st_mtimespec.tv_nsec / 1000);
            futimes(out, times);
        }
        if (close(out) != 0) {
            ok = false;
        }
        chmod(to, (st->st_mode & 0777) | 0600);
    }
    if (in >= 0) {
        close(in);
    }
    free(buffer);
    return ok;
}

/* Copies a file, or a folder with all in it. Links and devices are left out: a link leads out of
 * what the person dragged. So are Finder's notes on a folder's look, which mean nothing to Windows. */
static bool CopyTree(CopyJob *j, const char *from, const char *to, int depth)
{
    struct stat_ st;

    if (j->cancel || depth > 64) {
        return false;
    }
    if (lstat(from, &st) != 0) {
        if (Denied()) {
            j->denied = 1;
        }
        return false;
    }
    if ((st.st_mode & S_IFMT) == S_IFREG) {
        return CopyFile(j, from, to, &st);
    }
    if ((st.st_mode & S_IFMT) != S_IFDIR) {
        return true;
    }
    if (mkdir(to, 0755) != 0 && errno != EEXIST) {
        if (Denied()) {
            j->denied = 1;
        }
        return false;
    }
    @autoreleasepool {
        id error = nil;
        id names = [[Cls("NSFileManager") defaultManager] contentsOfDirectoryAtPath:Str(from) error:&error];
        NSUInteger i, n = [names count];
        if (!names) {
            /* 257: macOS did not allow the folder to be read (NSFileReadNoPermissionError). */
            if ([error code] == 257) {
                j->denied = 1;
            }
            return false;
        }
        for (i = 0; i < n; i++) {
            @autoreleasepool {
                const char *name = CStr([names objectAtIndex:i]);
                size_t a = strlen(from) + strlen(name) + 2, b = strlen(to) + strlen(name) + 2;
                char *f, *t;
                bool ok;
                if (!strcmp(name, ".DS_Store")) {
                    continue;
                }
                f = malloc(a);
                t = malloc(b);
                ok = f && t;
                if (ok) {
                    snprintf(f, a, "%s/%s", from, name);
                    snprintf(t, b, "%s/%s", to, name);
                    ok = CopyTree(j, f, t, depth + 1);
                }
                free(f);
                free(t);
                if (!ok) {
                    return false;
                }
            }
        }
    }
    return true;
}

static void *CopyThread(void *arg)
{
    CopyJob *j = arg;
    int result = 1, i;

    if (j->probe) {
        /* A first byte, or the folder opened: macOS asks the person here where it never has. */
        struct stat_ st;
        int fd = open(j->probe, O_RDONLY | O_CLOEXEC);
        char c;
        if (fd < 0) {
            result = Denied() ? 3 : 2;
        } else {
            if (stat(j->probe, &st) == 0 && (st.st_mode & S_IFMT) == S_IFREG && read(fd, &c, 1) < 0 && Denied()) {
                result = 3;
            }
            close(fd);
        }
    }
    for (i = 0; result == 1 && i < j->n; i++) {
        if (!CopyTree(j, j->from[i], j->to[i], 0)) {
            result = j->denied ? 3 : 2;
        }
    }
    pthread_mutex_lock(&g_copy_lock);
    if (j->orphan) {
        pthread_mutex_unlock(&g_copy_lock);
        if (j->made) {
            @autoreleasepool {
                [[Cls("NSFileManager") defaultManager] removeItemAtPath:Str(j->made) error:NULL];
            }
        }
        FreeJob(j);
        return NULL;
    }
    j->state = result;
    pthread_mutex_unlock(&g_copy_lock);
    return NULL;
}

/* Starts a copy of the files @from names to the places @to names; NULL where it could not. */
static CopyJob *StartCopy(id from, id to, id probe, id made)
{
    CopyJob *j = calloc(1, sizeof(*j));
    NSUInteger i, n = [from count];
    pthread_t thread;

    if (!j) {
        return NULL;
    }
    j->from = calloc(n + 1, sizeof(char *));
    j->to = calloc(n + 1, sizeof(char *));
    if (!j->from || !j->to) {
        FreeJob(j);
        return NULL;
    }
    for (i = 0; i < n; i++) {
        j->from[i] = strdup(CStr([from objectAtIndex:i]));
        j->to[i] = strdup(CStr([to objectAtIndex:i]));
        j->n = (int)i + 1;
        if (!j->from[i] || !j->to[i]) {
            FreeJob(j);
            return NULL;
        }
    }
    j->probe = probe ? strdup(CStr(probe)) : NULL;
    j->made = made ? strdup(CStr(made)) : NULL;
    if (pthread_create(&thread, NULL, CopyThread, j) != 0) {
        FreeJob(j);
        return NULL;
    }
    pthread_detach(thread);
    return j;
}

/* How a copy stands: 0 while it runs. */
static int CopyState(CopyJob *j)
{
    int state;
    pthread_mutex_lock(&g_copy_lock);
    state = j->state;
    pthread_mutex_unlock(&g_copy_lock);
    return state;
}

/* Gives a copy up: it ends at its next piece, or once macOS has its answer, and takes away what it made. */
static void GiveUpCopy(CopyJob *j)
{
    pthread_mutex_lock(&g_copy_lock);
    if (j->state == 0) {
        j->cancel = 1;
        j->orphan = 1;
        pthread_mutex_unlock(&g_copy_lock);
        return;
    }
    pthread_mutex_unlock(&g_copy_lock);
    if (j->made) {
        [[Cls("NSFileManager") defaultManager] removeItemAtPath:Str(j->made) error:NULL];
    }
    FreeJob(j);
}

/* ------------------------------------------------------------------- drag and drop */

/*
 * Drops from Windows. macOS takes a drop from a drag alone, and a drag begins with a mouse button
 * going down in a window of the program that owns what is dragged. So the agent has a small clear
 * window of its own: for a drop it puts the window under the pointer, presses the mouse button
 * there with an event of its own, begins a drag of the files or the text in the window's view as
 * that press arrives, takes the window out from under the pointer, moves the pointer a few points
 * and lets the button go. The app under the pointer then takes the drop as from any other app.
 * AppKit runs a drag in a loop of its own on the main thread, until the button goes up: the
 * pointer's events come from a second thread meanwhile. Events of the agent's own need
 * Accessibility, as its other work in Coherence does. (Tried on macOS 27.2: a file dropped so
 * into a Finder window was copied there.)
 *
 * macOS counts the folders Windows shares as network volumes, which a program reads once the
 * person allowed it ("vMac-M Agent" would like to access files on a network volume). Until then
 * the app under the pointer never learns of a drag of such a file, whichever way the pasteboard
 * names it, and no word of that reaches the program that drags (tried on macOS 27.2 on Finder,
 * TextEdit and a window made for the test; with the permission the same drags arrive). So a
 * first byte of the drop's files is read before anything else, on the thread that copies (see
 * the copies above): macOS asks the person then, in a window Coherence shows like any other.
 *
 * A file of a folder Windows shares is dropped where it is: what the app saves there is Windows'
 * file. The others, which vMac-M copied into the transfer folder, come to the Mac's own disk
 * first, into a folder of the agent's cache: the transfer folder keeps nothing for long. vMac-M
 * hears how far the copy is (MSG_DROPPING),
 * and that the drop begins: it keeps Windows' pointer off macOS's for that moment. The copies
 * stay a day for the app that took them, and for good once a person changed one: an app may have
 * opened the copy itself.
 */

static bool g_dragdrop;                 /* vMac-M passes drags on between Windows and macOS */
static id g_app;                        /* NSApplication, made with the first drop */
static id g_drop_window;
static id g_drop_items;                 /* what the drag in the making carries */
/* Where a drop stands between the two threads at work on it: the press is on its way; the drag
 * began with it; or the pointer's thread gave the press up, and a press that still arrives begins
 * nothing. Only one of the two turns it from the first, so no drag begins after its button's
 * release is on its way: that drag would wait for a release for good, and the agent with it. */
enum { DROP_PRESSED, DROP_BEGAN, DROP_GIVEN_UP };
static volatile int g_drop_phase;
static volatile bool g_drop_began, g_drop_ended, g_drop_pointer_done;
static bool g_dropping;
static unsigned long g_drop_operation;
static CGPoint g_drop_point;

static void DropMouseDown(id self, SEL cmd, id event)
{
    @autoreleasepool {
        id items = Array();
        NSUInteger i, n = [g_drop_items count];
        if (!g_dropping || !__sync_bool_compare_and_swap(&g_drop_phase, DROP_PRESSED, DROP_BEGAN)) {
            /* No drop in the works, or its press came too late: see the phases above. */
            return;
        }
        for (i = 0; i < n; i++) {
            id writer = [g_drop_items objectAtIndex:i];
            id item = [[Cls("NSDraggingItem") alloc] initWithPasteboardWriter:writer];
            NSRect frame = { { 4, 4 }, { 32, 32 } };
            id icon = [writer isKindOfClass:Cls("NSURL")]
                ? [[Cls("NSWorkspace") sharedWorkspace] iconForFile:[writer path]] : nil;
            [item setDraggingFrame:frame contents:icon];
            [items addObject:item];
        }
        if ([self beginDraggingSessionWithItems:items event:event source:self] != nil) {
            g_drop_began = true;
        } else {
            g_drop_phase = DROP_GIVEN_UP;
        }
    }
}

static BOOL DropAcceptsFirstMouse(id self, SEL cmd, id event)
{
    return YES;
}

/* What the app that takes the drop may do with it: copy it, or what it thinks best. */
static unsigned long DropOperations(id self, SEL cmd, id session, long context)
{
    return 1 | 4; /* NSDragOperationCopy | NSDragOperationGeneric */
}

static void DropEnded(id self, SEL cmd, id session, NSPoint point, unsigned long operation)
{
    g_drop_operation = operation;
    g_drop_ended = true;
}

/* The drag begins: the window goes out from under the pointer, where the app the drop is for lies. */
static void DropWillBegin(id self, SEL cmd, id session, NSPoint point)
{
    NSRect away = { { -400, -400 }, { 40, 40 } };
    [g_drop_window setFrame:away display:NO];
}

static void PostMouse(uint32_t kind, CGPoint p)
{
    CGEventRef e = CGEventCreateMouseEvent(NULL, kind, p, 0);
    if (e) {
        CGEventPost(0, e);
        CFRelease(e);
    }
}

/* The pointer's part in a drop, on a thread of its own: the press, a few steps once the drag has
 * begun, a moment for the app under it to say whether it takes the drag, and the release. */
static void *DropPointer(void *arg)
{
    CGPoint p = g_drop_point, near = { p.x + 5, p.y + 5 }, nearer = { p.x + 2, p.y + 2 };
    int k;

    PostMouse(kCGEventMouseMoved, p);
    usleep(30000);
    PostMouse(kCGEventLeftMouseDown, p);
    /* The press reaches the agent's window in a few milliseconds; a busy Mac takes longer. */
    for (k = 0; k < 200 && g_drop_phase == DROP_PRESSED; k++) {
        usleep(10000);
    }
    if (__sync_bool_compare_and_swap(&g_drop_phase, DROP_PRESSED, DROP_GIVEN_UP) || g_drop_phase == DROP_GIVEN_UP) {
        PostMouse(kCGEventLeftMouseUp, p);
        g_drop_pointer_done = true;
        return NULL;
    }
    usleep(80000);
    PostMouse(kCGEventLeftMouseDragged, near);
    usleep(60000);
    PostMouse(kCGEventLeftMouseDragged, nearer);
    usleep(60000);
    PostMouse(kCGEventLeftMouseDragged, p);
    usleep(300000);
    PostMouse(kCGEventLeftMouseUp, p);
    /* The drag ends with the release. One that got lost on its way is sent again: the agent's
       main thread is inside the drag until then. */
    for (k = 0; k < 12 && !g_drop_ended; k++) {
        usleep(500000);
        if (!g_drop_ended) {
            PostMouse(kCGEventLeftMouseUp, p);
        }
    }
    g_drop_pointer_done = true;
    return NULL;
}

/* Lets AppKit work for @seconds: it hands the agent's window its events, and runs the drag. */
static void Pump(double seconds)
{
    uint64_t until = NowMs() + (uint64_t)(seconds * 1000);
    do {
        @autoreleasepool {
            id event = [g_app nextEventMatchingMask:~0ULL
                                          untilDate:[Cls("NSDate") dateWithTimeIntervalSinceNow:0.005]
                                             inMode:(__bridge id)kCFRunLoopDefaultMode
                                            dequeue:YES];
            if (event) {
                [g_app sendEvent:event];
            }
        }
    } while (NowMs() < until);
}

static bool MakeDropWindow(void)
{
    if (!g_drop_window) {
        NSRect frame = { { 0, 0 }, { 40, 40 } };
        Class view = objc_allocateClassPair(Cls("NSView"), "VMacDropSource", 0);
        id content;
        if (!view) {
            return false;
        }
        class_addMethod(view, sel_registerName("mouseDown:"), (IMP)DropMouseDown, "v@:@");
        class_addMethod(view, sel_registerName("acceptsFirstMouse:"), (IMP)DropAcceptsFirstMouse, "B@:@");
        class_addMethod(view, sel_registerName("draggingSession:sourceOperationMaskForDraggingContext:"),
                        (IMP)DropOperations, "Q@:@q");
        class_addMethod(view, sel_registerName("draggingSession:endedAtPoint:operation:"),
                        (IMP)DropEnded, "v@:@{CGPoint=dd}Q");
        class_addMethod(view, sel_registerName("draggingSession:willBeginAtPoint:"),
                        (IMP)DropWillBegin, "v@:@{CGPoint=dd}");
        objc_registerClassPair(view);
        g_app = [Cls("NSApplication") sharedApplication];
        [g_app setActivationPolicy:1]; /* an app without a Dock icon or a menu bar */
        g_drop_window = [[Cls("NSWindow") alloc] initWithContentRect:frame styleMask:0 backing:2 defer:NO];
        [g_drop_window setReleasedWhenClosed:NO];
        [g_drop_window setLevel:1000];  /* above every app's windows and menus */
        [g_drop_window setOpaque:NO];
        /* All but clear: macOS gives a click to the window below where one is wholly clear. */
        [g_drop_window setBackgroundColor:[Cls("NSColor") colorWithWhite:0 alpha:0.02]];
        [g_drop_window setHasShadow:NO];
        [g_drop_window setIgnoresMouseEvents:NO];
        content = [[(id)view alloc] initWithFrame:frame];
        [g_drop_window setContentView:content];
    }
    return g_drop_window != nil;
}

static long long g_drop_id;             /* vMac-M's number of the drop in the works */

static void DroppedFor(long long drop, bool ok, const char *why)
{
    id r = Dict();
    [r setObject:Num(drop) forKey:@"id"];
    [r setObject:Bool(ok) forKey:@"ok"];
    if (why) {
        [r setObject:Str(why) forKey:@"why"];
    }
    SendJson(MSG_DROPPED, r);
}

static void Dropped(bool ok, const char *why)
{
    DroppedFor(g_drop_id, ok, why);
}

/* Drops what @items holds, the copies of files or a text, at a point of the screen. */
static void DropNow(CGPoint p, id items)
{
    CGRect screen = CGDisplayBounds(CGMainDisplayID());
    NSRect frame;
    pthread_t pointer;
    id begins;
    int k;

    if (![items count] || !MakeDropWindow()) {
        Dropped(false, "nothing");
        return;
    }
    begins = Dict();
    [begins setObject:Num(g_drop_id) forKey:@"id"];
    [begins setObject:Bool(true) forKey:@"begin"];
    SendJson(MSG_DROPPING, begins);
    /* AppKit counts from the bottom of the screen. */
    frame.origin.x = p.x - 20;
    frame.origin.y = screen.size.height - p.y - 20;
    frame.size.width = frame.size.height = 40;
    g_drop_items = items;
    g_drop_phase = DROP_PRESSED;
    g_dropping = true;
    g_drop_began = g_drop_ended = g_drop_pointer_done = false;
    g_drop_operation = 0;
    g_drop_point = p;
    [g_drop_window setFrame:frame display:YES];
    [g_drop_window orderFrontRegardless];
    /* A moment for the window, for vMac-M to hold its pointer, and for the app the drop is for,
       which vMac-M had come to the front. */
    Pump(0.15);
    if (pthread_create(&pointer, NULL, DropPointer, NULL) != 0) {
        [g_drop_window orderOut:nil];
        g_dropping = false;
        g_drop_items = nil;
        Dropped(false, "no drag");
        return;
    }
    pthread_detach(pointer);
    /* The drag runs inside one of these, from its start to the button's release. */
    for (k = 0; k < 1000 && !(g_drop_pointer_done && (g_drop_ended || !g_drop_began)); k++) {
        Pump(0.01);
    }
    /* A drag the app took a while over: its end is waited for, a moment longer. */
    for (k = 0; k < 150 && g_drop_began && !g_drop_ended; k++) {
        Pump(0.01);
    }
    [g_drop_window orderOut:nil];
    g_dropping = false;
    g_drop_items = nil;
    if (!g_drop_began) {
        Dropped(false, "no drag");
    } else {
        Dropped(g_drop_ended && g_drop_operation != 0, g_drop_ended && g_drop_operation == 0 ? "refused" : NULL);
    }
}

static CopyJob *g_import;                /* the copy that brings a drop's files to the Mac's disk */
static id g_import_dir;                 /* the folder it fills, where a file comes over */
static id g_import_names;               /* what it makes there: a name each, or the path of a file that stays where it is */
static CGPoint g_import_point;          /* where the drop is for */
static uint64_t g_import_next;          /* when vMac-M next hears how far it is */
static unsigned g_import_count;

/* The bytes of the files in a folder, and whether a person changed one after @since. */
static long long FolderBytes(id dir, double since, bool *changed)
{
    id e = [[Cls("NSFileManager") defaultManager] enumeratorAtPath:dir];
    long long bytes = 0;

    for (;;) {
        @autoreleasepool {
            id a;
            if (![e nextObject]) {
                break;
            }
            a = [e fileAttributes];
            if (![[a objectForKey:@"NSFileType"] isEqual:@"NSFileTypeRegular"]) {
                continue;
            }
            bytes += [[a objectForKey:@"NSFileSize"] longLongValue];
            if (changed && [[a objectForKey:@"NSFileModificationDate"] timeIntervalSince1970] > since) {
                *changed = true;
            }
        }
    }
    return bytes;
}

/* The copies of drops over a day ago go, but for those a person changed since; so does what a
 * copy that never ended left. A folder's name begins with the time its copy ended. */
static void CleanDrops(void)
{
    @autoreleasepool {
        id manager = [Cls("NSFileManager") defaultManager];
        id root = CacheDir("Drops");
        id names = [manager contentsOfDirectoryAtPath:root error:NULL];
        NSUInteger i, n = [names count];
        double now = (double)time(NULL);

        for (i = 0; i < n; i++) {
            id name = [names objectAtIndex:i];
            id dir = [root stringByAppendingPathComponent:name];
            double made = (double)[name longLongValue];
            bool changed = false;
            if (made <= 0 || now - made < 86400 || (g_import_dir && [dir isEqual:g_import_dir])) {
                continue;
            }
            if (![name hasSuffix:@".part"]) {
                FolderBytes(dir, made + 2, &changed);
            }
            if (!changed) {
                [manager removeItemAtPath:dir error:NULL];
            }
        }
    }
}

/* Gives up the copy of a drop's files that runs, with what it made. */
static void EndImport(void)
{
    if (g_import) {
        GiveUpCopy(g_import);
        g_import = NULL;
    }
    g_import_dir = nil;
    g_import_names = nil;
}

/* A name for a copy that no copy beside it has, whatever the case of its letters: the second
 * "Notes.txt" of a drop is "Notes 2.txt". */
static id NameBeside(id name, id taken)
{
    const char *s = CStr(name);
    const char *dot = strrchr(s, '.');
    char buffer[1100];
    id candidate = name;
    int k;

    for (k = 2; [taken containsObject:[candidate lowercaseString]]; k++) {
        if (dot && dot != s) {
            snprintf(buffer, sizeof(buffer), "%.*s %d%s", (int)(dot - s), s, k, dot);
        } else {
            snprintf(buffer, sizeof(buffer), "%s %d", s, k);
        }
        candidate = Str(buffer);
    }
    [taken addObject:[candidate lowercaseString]];
    return candidate;
}

/* Drops the files or the text vMac-M names at a point of the screen, as the comment above says,
 * or ends the copy of a drop's files. */
static void Drop(Message *m)
{
    @autoreleasepool {
        CGPoint p = { [[m->json objectForKey:@"x"] doubleValue], [[m->json objectForKey:@"y"] doubleValue] };
        id files = [m->json objectForKey:@"files"];
        id copies = [m->json objectForKey:@"copy"];
        id text = [m->json objectForKey:@"text"];
        id manager = [Cls("NSFileManager") defaultManager];
        id taken = Array(), from = Array(), to = Array();
        id probe = nil;
        long long drop = [[m->json objectForKey:@"id"] longLongValue];
        NSUInteger i, n = [files count];
        char sub[64];

        if ([[m->json objectForKey:@"cancel"] boolValue]) {
            if (g_import && drop == g_drop_id) {
                EndImport();
                Dropped(false, "cancelled");
            }
            return;
        }
        if (g_import || g_dropping) {
            /* One drop at a time: the one in the works goes on. */
            DroppedFor(drop, false, "busy");
            return;
        }
        g_drop_id = drop;
        if (!AXIsProcessTrusted()) {
            Dropped(false, "accessibility");
            return;
        }
        if (!n) {
            if (![text length]) {
                Dropped(false, "nothing");
            } else {
                DropNow(p, [Cls("NSArray") arrayWithObject:text]);
            }
            return;
        }
        CleanDrops();
        snprintf(sub, sizeof(sub), "Drops/%lld-%u.part", (long long)time(NULL), ++g_import_count);
        g_import_dir = CacheDir(sub);
        g_import_names = Array();
        for (i = 0; i < n; i++) {
            id path = [files objectAtIndex:i];
            id name;
            if (![path isKindOfClass:Cls("NSString")] || ![manager fileExistsAtPath:path isDirectory:NULL]) {
                continue;
            }
            if (!probe) {
                probe = path;
            }
            if (i >= [copies count] || ![[copies objectAtIndex:i] boolValue]) {
                /* A file of a folder Windows shares: the app gets it where it is. */
                [g_import_names addObject:path];
                continue;
            }
            /* Each file or folder that comes over gets a name of its own: two of one name come
               from different folders. */
            name = NameBeside([path lastPathComponent], taken);
            [g_import_names addObject:name];
            [from addObject:path];
            [to addObject:[g_import_dir stringByAppendingPathComponent:name]];
        }
        g_import_point = p;
        if (![from count]) {
            /* Nothing comes over: no folder for it. */
            g_import_dir = nil;
        }
        if (![g_import_names count]) {
            EndImport();
            Dropped(false, "nothing");
            return;
        }
        if ([from count] && ![manager createDirectoryAtPath:g_import_dir withIntermediateDirectories:YES
                                                  attributes:nil error:NULL]) {
            EndImport();
            Dropped(false, "copy");
            return;
        }
        g_import = StartCopy(from, to, probe, g_import_dir);
        if (!g_import) {
            if (g_import_dir) {
                [manager removeItemAtPath:g_import_dir error:NULL];
            }
            EndImport();
            Dropped(false, "copy");
            return;
        }
        g_import_next = NowMs() + 300;
    }
}

/* Follows the copy of a drop's files: vMac-M hears how far it is, and once it ended, the drop is made. */
static void CheckImport(void)
{
    int state;

    if (g_volumes_pid > 0 && waitpid(g_volumes_pid, NULL, WNOHANG) == g_volumes_pid) {
        g_volumes_pid = 0;
    }
    if (!g_import) {
        return;
    }
    state = CopyState(g_import);
    if (state == 0) {
        uint64_t now = NowMs();
        if (now >= g_import_next) {
            @autoreleasepool {
                id r = Dict();
                [r setObject:Num(g_drop_id) forKey:@"id"];
                [r setObject:Num(g_import->bytes) forKey:@"copied"];
                SendJson(MSG_DROPPING, r);
                g_import_next = now + 300;
            }
        }
        return;
    }
    @autoreleasepool {
        id items = Array();
        id dir = g_import_dir, names = g_import_names;
        NSUInteger i, n = [names count];
        char sub[64];
        id final;

        if (state != 1) {
            /* 3: macOS did not let the files be read. */
            EndImport();
            Dropped(false, state == 3 ? "volumes" : "copy");
            return;
        }
        FreeJob(g_import);
        g_import = NULL;
        /* The folder's name tells from now on when its copy ended. */
        snprintf(sub, sizeof(sub), "Drops/%lld-%u", (long long)time(NULL), g_import_count);
        final = dir ? CacheDir(sub) : nil;
        if (dir && rename(CStr(dir), CStr(final)) != 0) {
            final = dir;
        }
        g_import_dir = nil;
        g_import_names = nil;
        for (i = 0; i < n; i++) {
            id name = [names objectAtIndex:i];
            [items addObject:[Cls("NSURL") fileURLWithPath:[name hasPrefix:@"/"]
                ? name : [final stringByAppendingPathComponent:name]]];
        }
        DropNow(g_import_point, items);
    }
}

/*
 * Drags out of macOS. A drag puts what it carries on a pasteboard of its own; while the mouse
 * button is down, a change of that pasteboard is a drag that began. vMac-M learns what it carries:
 * the files, each with its size, and the text. Once the pointer leaves macOS's windows for
 * Windows, vMac-M has the files copied into the transfer folder (MSG_EXPORT), on the thread that
 * copies, and drags them on in Windows.
 */
static bool g_drag_button, g_drag_told;
static NSInteger g_drag_change;
static uint64_t g_drag_next;            /* when the drag's pasteboard is read again, where it held nothing yet */
static int g_drag_reads;
static CopyJob *g_export;
static id g_export_batch;

static void CheckDrag(void)
{
    bool down;

    if (g_export) {
        int state = CopyState(g_export);
        if (state != 0) {
            id r = Dict();
            [r setObject:g_export_batch forKey:@"batch"];
            [r setObject:Bool(state == 1) forKey:@"ok"];
            /* macOS did not let the agent read the files, or write to the folder Windows shares. */
            [r setObject:Bool(state == 3) forKey:@"denied"];
            SendJson(MSG_EXPORTED, r);
            FreeJob(g_export);
            g_export = NULL;
            g_export_batch = nil;
        }
    }
    if (!g_coherence || !g_dragdrop || g_dropping) {
        return;
    }
    down = CGEventSourceButtonState(0, 0);
    if (!down) {
        if (g_drag_button && g_drag_told) {
            id m = Dict();
            [m setObject:Bool(false) forKey:@"active"];
            SendJson(MSG_DRAG, m);
        }
        g_drag_button = g_drag_told = false;
        return;
    }
    @autoreleasepool {
        id pb = [Cls("NSPasteboard") pasteboardWithName:@"Apple CFPasteboard drag"];
        NSInteger change = [pb changeCount];
        if (!g_drag_button) {
            g_drag_button = true;
            g_drag_change = change;
            g_drag_reads = 0;
            g_drag_next = 0;
            return;
        }
        if (g_drag_told || change == g_drag_change) {
            return;
        }
        /* The app that drags empties the pasteboard first and fills it a moment later: one that
           holds nothing yet is read again, ten times a second, for two seconds. */
        if (NowMs() < g_drag_next) {
            return;
        }
        id m = Dict();
        id files = Array();
        id types = [pb types];
        id manager = [Cls("NSFileManager") defaultManager];
        if (HasType(types, @"public.file-url")) {
            id options = Dict();
            [options setObject:Bool(true) forKey:@"NSPasteboardURLReadingFileURLsOnlyKey"];
            id urls = [pb readObjectsForClasses:[Cls("NSArray") arrayWithObject:Cls("NSURL")] options:options];
            NSUInteger i, count = [urls count];
            for (i = 0; i < count && i < 512; i++) {
                id path = [[urls objectAtIndex:i] path];
                BOOL directory = NO;
                id f;
                if (!path || ![manager fileExistsAtPath:path isDirectory:&directory]) {
                    continue;
                }
                f = Dict();
                [f setObject:path forKey:@"path"];
                [f setObject:Bool(directory) forKey:@"folder"];
                if (!directory) {
                    id size = [[manager attributesOfItemAtPath:path error:NULL] objectForKey:@"NSFileSize"];
                    [f setObject:size ? size : Num(0) forKey:@"size"];
                }
                [files addObject:f];
            }
        }
        [m setObject:Bool(true) forKey:@"active"];
        [m setObject:files forKey:@"files"];
        if (![files count] && HasType(types, @"public.utf8-plain-text")) {
            id s = [pb stringForType:@"public.utf8-plain-text"];
            if ([s length] && [s lengthOfBytesUsingEncoding:NSUTF8StringEncoding] <= 256 * 1024) {
                [m setObject:s forKey:@"text"];
            }
        }
        if (![files count] && ![m objectForKey:@"text"] && ++g_drag_reads < 20) {
            g_drag_next = NowMs() + 100;
            return;
        }
        g_drag_told = true;
        SendJson(MSG_DRAG, m);
    }
}

/* Gives up the copy of a drag's files that runs: vMac-M takes away what it made in the transfer folder. */
static void EndExport(void)
{
    if (g_export) {
        GiveUpCopy(g_export);
        g_export = NULL;
    }
    g_export_batch = nil;
}

/* Copies the files vMac-M names into a folder of the transfer folder, or ends a copy that runs. */
static void Export(Message *m)
{
    @autoreleasepool {
        id files = [m->json objectForKey:@"files"];
        id batch = [m->json objectForKey:@"batch"];
        id manager = [Cls("NSFileManager") defaultManager];
        id from = Array(), to = Array();
        NSUInteger i, n = [files count];

        /* One copy at a time: a new drag, or vMac-M's word that the last is not wanted. */
        EndExport();
        if (!n || ![batch isKindOfClass:Cls("NSString")] || ![batch hasPrefix:@TRANSFER_ROOT "/out/"]) {
            return;
        }
        for (i = 0; i < n; i++) {
            id path = [files objectAtIndex:i];
            if ([path isKindOfClass:Cls("NSString")] && [manager fileExistsAtPath:path isDirectory:NULL]) {
                [from addObject:path];
                [to addObject:[batch stringByAppendingPathComponent:[path lastPathComponent]]];
            }
        }
        g_export = [from count] ? StartCopy(from, to, nil, nil) : NULL;
        if (!g_export) {
            id r = Dict();
            [r setObject:batch forKey:@"batch"];
            [r setObject:Bool(false) forKey:@"ok"];
            SendJson(MSG_EXPORTED, r);
        } else {
            g_export_batch = batch;
        }
    }
}

/* ----------------------------------------------------------------------- open in Windows */

/*
 * Files of this Mac that a program of Windows opens. "vmac-open FILE..." and the app "Open in
 * Windows", which runs it, leave a request in the cache folder: a text file ID.open whose first
 * line says "open" or "choose" and whose other lines name the files by their full paths. The
 * agent takes it, and writes ID.done beside it at the end: "ok", or the reason why not, for
 * vmac-open to print.
 *
 * A file in a folder Windows shares with the Mac is Windows' own: vMac-M opens it where it is.
 * Any other gets a copy in the transfer folder, under "windows", and the program of Windows
 * opens that. What the program saves there, the agent carries back to the file: the copy changed
 * since the agent last looked, and was the same at two looks, so the program is not in the middle
 * of saving it. Where the file changed in macOS too, nothing is written over: Windows' version
 * goes beside it, named "(from Windows)", the person hears of it, and what the program saves
 * after that goes to that version. A copy nobody opened or changed for three days goes.
 */

#define OPEN_NOT_THERE "vMac-M does not answer on Windows: start its app there, then open the file again."

static id g_shares;                 /* the folders of macOS that are Windows' own, from vMac-M's configuration */
static id g_open_mirrors;           /* the copies: path, copy, size, time, copySize, copyTime, opened */
static id g_open_requests;          /* the requests vMac-M has not answered to the end, by their IDs */
static id g_open_queue;             /* those of them whose copies wait for the copy that runs */
static id g_open_seen;              /* a changed copy's size and time at the look before */
static id g_open_request;           /* the request whose copies are being made */
static id g_open_carry;             /* the copy that is being carried back */
static CopyJob *g_open_job;
static uint64_t g_open_spooled, g_open_looked, g_open_cleaned;

static id OpenDir(void)
{
    return CacheDir("Open");
}

static bool StatOf(id path, long long *size, long long *mtime, bool *folder, unsigned *mode)
{
    struct stat_ st;

    if (stat(CStr(path), &st) != 0) {
        return false;
    }
    if (size) {
        *size = st.st_size;
    }
    if (mtime) {
        *mtime = (long long)st.st_mtimespec.tv_sec;
    }
    if (folder) {
        *folder = (st.st_mode & S_IFMT) == S_IFDIR;
    }
    if (mode) {
        *mode = st.st_mode & 07777;
    }
    return true;
}

/* The folder a file lies in. */
static id DirOf(id path)
{
    const char *p = CStr(path), *slash = strrchr(p, '/');
    char buffer[1400];

    snprintf(buffer, sizeof(buffer), "%.*s", slash && slash != p ? (int)(slash - p) : 1, p);
    return Str(buffer);
}

static void LoadMirrors(void)
{
    g_open_mirrors = Array();
    g_open_requests = Dict();
    g_open_queue = Array();
    g_open_seen = Dict();
    @autoreleasepool {
        id data = [Cls("NSData") dataWithContentsOfFile:[OpenDir() stringByAppendingPathComponent:@"mirrors.json"]];
        /* 1: containers that take changes */
        id list = data ? [Cls("NSJSONSerialization") JSONObjectWithData:data options:1 error:NULL] : nil;
        NSUInteger i, n = [list isKindOfClass:Cls("NSArray")] ? [list count] : 0;
        for (i = 0; i < n; i++) {
            id m = [list objectAtIndex:i];
            if ([m isKindOfClass:Cls("NSDictionary")] && [[m objectForKey:@"path"] isKindOfClass:Cls("NSString")] &&
                [[m objectForKey:@"copy"] isKindOfClass:Cls("NSString")] &&
                [[m objectForKey:@"copy"] hasPrefix:@TRANSFER_ROOT "/windows/"]) {
                [g_open_mirrors addObject:m];
            }
        }
    }
}

static void SaveMirrors(void)
{
    @autoreleasepool {
        id data = [Cls("NSJSONSerialization") dataWithJSONObject:g_open_mirrors options:0 error:NULL];
        [[Cls("NSFileManager") defaultManager] createDirectoryAtPath:OpenDir() withIntermediateDirectories:YES
                                                        attributes:nil error:NULL];
        [data writeToFile:[OpenDir() stringByAppendingPathComponent:@"mirrors.json"] atomically:YES];
    }
}

static id MirrorOf(id path)
{
    NSUInteger i, n = [g_open_mirrors count];

    for (i = 0; i < n; i++) {
        id m = [g_open_mirrors objectAtIndex:i];
        if ([[m objectForKey:@"path"] isEqualToString:path]) {
            return m;
        }
    }
    return nil;
}

/* Whether a file is as a copy's record has it under two of its keys. */
static bool SameAs(id mirror, id sizeKey, id timeKey, long long size, long long mtime)
{
    return [mirror objectForKey:sizeKey] && [[mirror objectForKey:sizeKey] longLongValue] == size &&
           [[mirror objectForKey:timeKey] longLongValue] == mtime;
}

/* Whether a file lies in a folder that is Windows' own: a shared folder, or the transfer folder. */
static bool UnderShare(id path)
{
    NSUInteger i, n = [g_shares count];

    if ([path hasPrefix:@TRANSFER_ROOT "/"]) {
        return true;
    }
    for (i = 0; i < n; i++) {
        id root = [g_shares objectAtIndex:i];
        if ([root isKindOfClass:Cls("NSString")] && [root length] > 1 &&
            ([path isEqualToString:root] || [path hasPrefix:[root stringByAppendingString:@"/"]])) {
            return true;
        }
    }
    return false;
}

/* The answer to a request, which vmac-open waits for: "ok", or why not. The request is done with. */
static void OpenAnswer(id ident, const char *text)
{
    char tmp[1400], done[1400];
    int fd;

    [g_open_requests removeObjectForKey:ident];
    snprintf(tmp, sizeof(tmp), "%s/%s.answer", CStr(OpenDir()), CStr(ident));
    snprintf(done, sizeof(done), "%s/%s.done", CStr(OpenDir()), CStr(ident));
    fd = open(tmp, O_WRONLY | O_CREAT | O_TRUNC | O_CLOEXEC, 0600);
    if (fd < 0) {
        return;
    }
    write(fd, text, strlen(text));
    write(fd, "\n", 1);
    close(fd);
    rename(tmp, done);
}

/* Something the person should hear in Windows: vMac-M shows it there. */
static void OpenNote(const char *text)
{
    Log("open in Windows: a note for the person");
    if (g_fd >= 0 && g_configured) {
        id m = Dict();
        [m setObject:Str(text) forKey:@"text"];
        SendJson(MSG_NOTE, m);
    }
}

/* The copies of a request are as their files: both sides are remembered as they agree now. */
static void RecordMirrors(id request)
{
    id made = [request objectForKey:@"mirrors"];
    NSUInteger i, n = [made count];

    for (i = 0; i < n; i++) {
        id m = [made objectAtIndex:i];
        long long size = 0, mtime = 0, csize = 0, ctime = 0;
        if (!StatOf([m objectForKey:@"path"], &size, &mtime, NULL, NULL) ||
            !StatOf([m objectForKey:@"copy"], &csize, &ctime, NULL, NULL)) {
            continue;
        }
        [m setObject:Num(size) forKey:@"size"];
        [m setObject:Num(mtime) forKey:@"time"];
        [m setObject:Num(csize) forKey:@"copySize"];
        [m setObject:Num(ctime) forKey:@"copyTime"];
        [m setObject:Num((long long)time(NULL)) forKey:@"opened"];
        if (![g_open_mirrors containsObject:m]) {
            [g_open_mirrors addObject:m];
        }
    }
    if (n) {
        SaveMirrors();
    }
}

/*
 * Tells vMac-M of a request: first what is to open, so that Windows says whether it opens such
 * files and where the copies go; then, with @ready, that the copies are there.
 */
static void SendOpen(id request, bool ready)
{
    id m = Dict();

    [m setObject:[request objectForKey:@"id"] forKey:@"id"];
    [m setObject:[request objectForKey:@"choose"] forKey:@"choose"];
    [m setObject:[request objectForKey:@"files"] forKey:@"files"];
    [m setObject:Bool(ready) forKey:@"ready"];
    [request setObject:Num((long long)NowMs()) forKey:@"sent"];
    SendJson(MSG_OPEN_IN_WINDOWS, m);
}

/* Reads a request and asks vMac-M whether Windows opens its files, and where the copies go that Windows needs. */
static void TakeRequest(id ident, id file)
{
    id data = [Cls("NSData") dataWithContentsOfFile:file];
    const char *bytes = [data bytes];
    NSUInteger length = [data length], at = 0, line = 0, i, n;
    id request = Dict(), paths = Array(), files = Array(), made = Array();
    bool choose = false;
    char text[1700];

    unlink(CStr(file));
    if (!data || length > 512 * 1024) {
        OpenAnswer(ident, "The request could not be read.");
        return;
    }
    while (at < length) {
        NSUInteger end = at;
        while (end < length && bytes[end] != '\n') {
            end++;
        }
        if (line == 0) {
            choose = end - at == 6 && !memcmp(bytes + at, "choose", 6);
        } else if (end > at && bytes[at] == '/') {
            id path = [[Cls("NSString") alloc] initWithBytes:bytes + at length:end - at encoding:NSUTF8StringEncoding];
            if (path) {
                [paths addObject:path];
            }
        }
        line++;
        at = end + 1;
    }
    n = [paths count];
    if (!n || n > 64) {
        OpenAnswer(ident, n ? "Those are more than 64 files at once." : "Name the files to open in Windows: vmac-open FILE...");
        return;
    }
    for (i = 0; i < n; i++) {
        id path = [paths objectAtIndex:i];
        long long csize = 0, ctime = 0;
        bool folder = false, direct;
        id f = Dict();
        if (!StatOf(path, NULL, NULL, &folder, NULL)) {
            snprintf(text, sizeof(text), "There is no file %s.", CStr(path));
            OpenAnswer(ident, text);
            return;
        }
        direct = UnderShare(path);
        [f setObject:path forKey:@"path"];
        [f setObject:Bool(folder) forKey:@"folder"];
        [f setObject:Bool(direct) forKey:@"direct"];
        if (!direct) {
            id mirror = MirrorOf(path);
            if (folder) {
                snprintf(text, sizeof(text), "%s is a folder Windows does not share with this Mac. Windows opens the folders it shares, and files from everywhere.",
                         CStr([path lastPathComponent]));
                OpenAnswer(ident, text);
                return;
            }
            if (mirror && !StatOf([mirror objectForKey:@"copy"], &csize, &ctime, NULL, NULL)) {
                /* Its copy is gone: a new one, in a new place. */
                mirror = nil;
            }
            if (mirror && !SameAs(mirror, @"copySize", @"copyTime", csize, ctime)) {
                /* What Windows saved in the copy goes back to the file first. */
                snprintf(text, sizeof(text), "What Windows saved in %s is on its way back to the file: open it again in a moment.",
                         CStr([path lastPathComponent]));
                OpenAnswer(ident, text);
                return;
            }
            if (!mirror) {
                mirror = Dict();
                [mirror setObject:path forKey:@"path"];
            }
            [made addObject:mirror];
            /* Where the copy is, below the transfer folder: none yet for a file Windows opens the first time. */
            [f setObject:[mirror objectForKey:@"copy"] ? Str(CStr([mirror objectForKey:@"copy"]) + sizeof(TRANSFER_ROOT)) : @"" forKey:@"copy"];
            /* macOS has the file from the internet. */
            [f setObject:Bool(getxattr(CStr(path), "com.apple.quarantine", NULL, 0, 0, 0) >= 0) forKey:@"downloaded"];
        }
        [files addObject:f];
    }
    [request setObject:ident forKey:@"id"];
    [request setObject:Bool(choose) forKey:@"choose"];
    [request setObject:files forKey:@"files"];
    [request setObject:made forKey:@"mirrors"];
    [g_open_requests setObject:request forKey:ident];
    SendOpen(request, false);
}

/* Makes the copies of a request whose places vMac-M named; with none to make, the files are ready at once. */
static void StartCopies(id request)
{
    id made = [request objectForKey:@"mirrors"], ident = [request objectForKey:@"id"];
    id from = Array(), to = Array();
    NSUInteger i, n = [made count];

    for (i = 0; i < n; i++) {
        id m = [made objectAtIndex:i];
        id path = [m objectForKey:@"path"], copy = [m objectForKey:@"copy"];
        long long size = 0, mtime = 0;
        if (!StatOf(path, &size, &mtime, NULL, NULL)) {
            OpenAnswer(ident, "The file is gone.");
            return;
        }
        /* A copy that is as the file was when both last agreed stays as it is. */
        if (!StatOf(copy, NULL, NULL, NULL, NULL) || !SameAs(m, @"size", @"time", size, mtime)) {
            /* The file changed in macOS since: its copy is made anew, in the same place. */
            if (StatOf(copy, NULL, NULL, NULL, NULL) && unlink(CStr(copy)) != 0) {
                char text[1700];
                snprintf(text, sizeof(text), "A program of Windows has the earlier copy of %s open: close the file there, then open it again.",
                         CStr([path lastPathComponent]));
                OpenAnswer(ident, text);
                return;
            }
            [from addObject:path];
            [to addObject:copy];
        }
    }
    if (![from count]) {
        RecordMirrors(request);
        SendOpen(request, true);
        return;
    }
    /* The folder of the first copy opened first: macOS asks the person here where it never has. */
    g_open_job = StartCopy(from, to, DirOf([to objectAtIndex:0]), nil);
    if (!g_open_job) {
        OpenAnswer(ident, "The copy for Windows could not start.");
        return;
    }
    g_open_request = request;
}

/* vMac-M's word on a request: where its copies go, that Windows opened the files, or why it does not. */
static void OpenedInWindows(Message *m)
{
    @autoreleasepool {
        id ident = [m->json objectForKey:@"id"];
        id why = [m->json objectForKey:@"why"];
        id places = [m->json objectForKey:@"places"];
        id request = [ident isKindOfClass:Cls("NSString")] ? [g_open_requests objectForKey:ident] : nil;
        id files, made;
        NSUInteger i, k = 0, mirror = 0;

        if (!request) {
            return;
        }
        if (![[m->json objectForKey:@"ok"] boolValue]) {
            OpenAnswer(ident, [why isKindOfClass:Cls("NSString")] && [why length] ? CStr(why) : "Windows did not open it.");
            return;
        }
        if ([[m->json objectForKey:@"done"] boolValue]) {
            OpenAnswer(ident, "ok");
            return;
        }
        /* The places of the copies that have none yet, in the order of the files. */
        files = [request objectForKey:@"files"];
        made = [request objectForKey:@"mirrors"];
        for (i = 0; i < [files count]; i++) {
            id f = [files objectAtIndex:i];
            id m2;
            if ([[f objectForKey:@"direct"] boolValue]) {
                continue;
            }
            m2 = [made objectAtIndex:mirror++];
            if ([[f objectForKey:@"copy"] length]) {
                continue;
            }
            id place = [places isKindOfClass:Cls("NSArray")] && k < [places count] ? [places objectAtIndex:k] : nil;
            k++;
            if (![place isKindOfClass:Cls("NSString")] || ![place hasPrefix:@"windows/"]) {
                OpenAnswer(ident, "vMac-M on Windows named no place for the copy.");
                return;
            }
            [f setObject:place forKey:@"copy"];
            id root = @TRANSFER_ROOT;
            [m2 setObject:[root stringByAppendingPathComponent:place] forKey:@"copy"];
        }
        [request setObject:Num((long long)NowMs()) forKey:@"sent"];
        if (g_open_job) {
            [g_open_queue addObject:request];
        } else {
            StartCopies(request);
        }
    }
}

/* A name beside a file for Windows' version of it: "Notes (from Windows).txt". */
static id Beside(id path)
{
    const char *p = CStr(path), *slash = strrchr(p, '/'), *dot = strrchr(p, '.');
    char buffer[1500];
    int k;

    if (dot && slash && dot < slash + 2) {
        /* no ending, or a name that begins with a dot */
        dot = NULL;
    }
    for (k = 1; k < 100; k++) {
        char tag[40];
        struct stat_ st;
        if (k == 1) {
            snprintf(tag, sizeof(tag), " (from Windows)");
        } else {
            snprintf(tag, sizeof(tag), " (from Windows %d)", k);
        }
        if (dot) {
            snprintf(buffer, sizeof(buffer), "%.*s%s%s", (int)(dot - p), p, tag, dot);
        } else {
            snprintf(buffer, sizeof(buffer), "%s%s", p, tag);
        }
        if (lstat(buffer, &st) != 0) {
            break;
        }
    }
    return Str(buffer);
}

/* Starts to carry a changed copy back: into a file beside its place first, which takes the place at the end. */
static void StartCarry(id m, long long csize, long long ctime)
{
    id path = [m objectForKey:@"path"];
    long long size = 0, mtime = 0;
    bool there = StatOf(path, &size, &mtime, NULL, NULL);
    /* Both changed: neither is written over. */
    bool both = there && !SameAs(m, @"size", @"time", size, mtime);
    id target = both ? Beside(path) : path;
    const char *t = CStr(target), *slash = strrchr(t, '/');
    char temp[1500];
    id carry = Dict();

    if (!slash) {
        return;
    }
    snprintf(temp, sizeof(temp), "%.*s/.%s.vmac-part", (int)(slash - t), t, slash + 1);
    /* What a carry that never ended left */
    unlink(temp);
    [carry setObject:m forKey:@"mirror"];
    [carry setObject:Str(temp) forKey:@"temp"];
    [carry setObject:target forKey:@"to"];
    [carry setObject:Bool(both) forKey:@"both"];
    [carry setObject:Num(csize) forKey:@"size"];
    [carry setObject:Num(ctime) forKey:@"time"];
    g_open_carry = carry;
    g_open_job = StartCopy([Cls("NSArray") arrayWithObject:[m objectForKey:@"copy"]],
                           [Cls("NSArray") arrayWithObject:Str(temp)], nil, nil);
}

/* What macOS keeps beside a file's content goes from one file to another: Finder's tags and comment, where it is from. */
static void CopyNotes(const char *from, const char *to)
{
    enum { NAMES = 16 * 1024, LARGEST = 1 << 20 };
    char *names = malloc(NAMES);
    ssize_t n = names ? listxattr(from, names, NAMES, 0) : -1, at = 0;

    while (at < n) {
        const char *name = names + at;
        ssize_t size = getxattr(from, name, NULL, 0, 0, 0);
        /* The resource fork is content, and its own way to read. */
        if (size >= 0 && size <= LARGEST && strcmp(name, "com.apple.ResourceFork")) {
            void *value = malloc(size ? (size_t)size : 1);
            if (value && getxattr(from, name, value, (size_t)size, 0, 0) == size) {
                setxattr(to, name, value, (size_t)size, 0, 0);
            }
            free(value);
        }
        at += (ssize_t)strlen(name) + 1;
    }
    free(names);
}

/* A copy is back in its file, or is not: the person hears where it is not, and where there are two versions now. */
static void EndCarry(bool ok)
{
    id c = g_open_carry, m = [c objectForKey:@"mirror"];
    id path = [m objectForKey:@"path"], target = [c objectForKey:@"to"], temp = [c objectForKey:@"temp"];
    bool both = [[c objectForKey:@"both"] boolValue];
    unsigned mode = 0;
    char text[1700];

    g_open_carry = nil;
    if (ok && !both && StatOf(path, NULL, NULL, NULL, &mode)) {
        /* The file keeps its permissions, its tags and its comment; its content is Windows'. */
        chmod(CStr(temp), mode);
        CopyNotes(CStr(path), CStr(temp));
    }
    if (ok && rename(CStr(temp), CStr(target)) != 0) {
        ok = false;
    }
    if (!ok) {
        unlink(CStr(temp));
    }
    /* As it was carried, or as it could not be: the same change is not tried over and over. */
    [m setObject:[c objectForKey:@"size"] forKey:@"copySize"];
    [m setObject:[c objectForKey:@"time"] forKey:@"copyTime"];
    if (ok) {
        long long size = 0, mtime = 0;
        if (both) {
            /* From now on the copy is the one of Windows' version: what Windows saves next goes there, and the file is macOS's alone. */
            [m setObject:target forKey:@"path"];
        }
        if (StatOf(target, &size, &mtime, NULL, NULL)) {
            [m setObject:Num(size) forKey:@"size"];
            [m setObject:Num(mtime) forKey:@"time"];
        }
    }
    SaveMirrors();
    if (!ok) {
        snprintf(text, sizeof(text), "What Windows saved in %s did not reach the file in macOS. Save it to another place from the program of Windows.",
                 CStr([path lastPathComponent]));
    } else if (both) {
        snprintf(text, sizeof(text), "%s changed in macOS and in Windows: Windows' version is saved as %s beside it.",
                 CStr([path lastPathComponent]), CStr([target lastPathComponent]));
    } else {
        Log("open in Windows: a file has what Windows saved");
        return;
    }
    OpenNote(text);
}

/* Looks at the copies: one that changed and is as it was at the look before goes back to its file. */
static void LookAtMirrors(void)
{
    NSUInteger i;
    bool changed = false;

    for (i = 0; i < [g_open_mirrors count]; i++) {
        id m = [g_open_mirrors objectAtIndex:i];
        id copy = [m objectForKey:@"copy"], seen;
        long long csize = 0, ctime = 0;
        char state[64];
        if (!StatOf(copy, &csize, &ctime, NULL, NULL)) {
            /* A program that saves may take the file away for a moment. Gone for half a minute, it is gone. */
            long long missing = [[m objectForKey:@"missing"] longLongValue] + 1;
            [g_open_seen removeObjectForKey:copy];
            if (missing >= 30) {
                [g_open_mirrors removeObjectAtIndex:i--];
                changed = true;
            } else {
                [m setObject:Num(missing) forKey:@"missing"];
            }
            continue;
        }
        if ([m objectForKey:@"missing"]) {
            [m removeObjectForKey:@"missing"];
        }
        if (SameAs(m, @"copySize", @"copyTime", csize, ctime)) {
            [g_open_seen removeObjectForKey:copy];
            continue;
        }
        snprintf(state, sizeof(state), "%lld %lld", csize, ctime);
        seen = [g_open_seen objectForKey:copy];
        if (!seen || strcmp(CStr(seen), state)) {
            [g_open_seen setObject:Str(state) forKey:copy];
            continue;
        }
        [g_open_seen removeObjectForKey:copy];
        StartCarry(m, csize, ctime);
        if (!g_open_job) {
            /* It could not start: as if carried, so that the next change is the next try. */
            g_open_carry = nil;
            [m setObject:Num(csize) forKey:@"copySize"];
            [m setObject:Num(ctime) forKey:@"copyTime"];
            changed = true;
            continue;
        }
        break;
    }
    if (changed) {
        SaveMirrors();
    }
}

/* Once an hour: copies nobody opened or changed for three days go, with the requests nobody waits for any more. */
static void CleanMirrors(void)
{
    @autoreleasepool {
        id manager = [Cls("NSFileManager") defaultManager];
        id names = [manager contentsOfDirectoryAtPath:OpenDir() error:NULL];
        id folders = [manager contentsOfDirectoryAtPath:@TRANSFER_ROOT "/windows" error:NULL];
        long long now = (long long)time(NULL);
        NSUInteger i, k;
        bool changed = false;

        for (i = 0; i < [g_open_mirrors count]; i++) {
            id m = [g_open_mirrors objectAtIndex:i];
            id copy = [m objectForKey:@"copy"];
            long long csize = 0, ctime = 0;
            if (now - [[m objectForKey:@"opened"] longLongValue] < 3 * 86400) {
                continue;
            }
            if (StatOf(copy, &csize, &ctime, NULL, NULL)) {
                if (!SameAs(m, @"copySize", @"copyTime", csize, ctime) || now - ctime < 3 * 86400) {
                    continue;
                }
                /* A program of Windows that still has the file keeps it. */
                [manager removeItemAtPath:DirOf(copy) error:NULL];
                if (StatOf(copy, NULL, NULL, NULL, NULL)) {
                    continue;
                }
            }
            [g_open_mirrors removeObjectAtIndex:i--];
            changed = true;
        }
        if (changed) {
            SaveMirrors();
        }
        /* Folders of copies no record names: left by a cache that was emptied. Their names begin with their time. */
        for (i = 0; i < [folders count]; i++) {
            id name = [folders objectAtIndex:i];
            id root = @TRANSFER_ROOT "/windows";
            id dir = [root stringByAppendingPathComponent:name];
            bool named = false;
            for (k = 0; k < [g_open_mirrors count] && !named; k++) {
                named = [[[g_open_mirrors objectAtIndex:k] objectForKey:@"copy"] hasPrefix:[dir stringByAppendingString:@"/"]];
            }
            if (!named && [name longLongValue] > 0 && now - [name longLongValue] > 3 * 86400) {
                [manager removeItemAtPath:dir error:NULL];
            }
        }
        for (i = 0; i < [names count]; i++) {
            id name = [names objectAtIndex:i];
            id file = [OpenDir() stringByAppendingPathComponent:name];
            long long mtime = 0;
            if (([name hasSuffix:@".done"] || [name hasSuffix:@".answer"] || [name hasSuffix:@".tmp"]) &&
                StatOf(file, NULL, &mtime, NULL, NULL) && now - mtime > 1200) {
                unlink(CStr(file));
            }
        }
    }
}

/* Takes new requests, ends the copy that runs, and looks at the copies Windows may have changed. */
static void CheckOpen(void)
{
    uint64_t now = NowMs();
    bool there = g_fd >= 0 && g_configured;

    if (!g_open_mirrors) {
        LoadMirrors();
    }
    if (g_open_job) {
        int state = CopyState(g_open_job);
        if (state == 0) {
            return;
        }
        FreeJob(g_open_job);
        g_open_job = NULL;
        if (g_open_request) {
            id request = g_open_request;
            id ident = [request objectForKey:@"id"];
            g_open_request = nil;
            if (![g_open_requests objectForKey:ident]) {
                /* Nobody waits for it any more. */
            } else if (state == 1) {
                RecordMirrors(request);
                if (there) {
                    SendOpen(request, true);
                } else {
                    OpenAnswer(ident, OPEN_NOT_THERE);
                }
            } else {
                OpenAnswer(ident, state == 3
                    ? "macOS asks whether vMac-M Agent may access the file, or files on a network volume: choose Allow, then open the file again."
                    : "The copy for Windows could not be made.");
            }
        } else if (g_open_carry) {
            EndCarry(state == 1);
        }
        return;
    }
    if ([g_open_queue count]) {
        id request = [g_open_queue objectAtIndex:0];
        [g_open_queue removeObjectAtIndex:0];
        if ([g_open_requests objectForKey:[request objectForKey:@"id"]]) {
            StartCopies(request);
        }
        return;
    }
    if ([g_open_requests count]) {
        @autoreleasepool {
            id keys = [g_open_requests allKeys];
            NSUInteger i, n = [keys count];
            for (i = 0; i < n; i++) {
                id key = [keys objectAtIndex:i];
                /* Windows may ask its person first: five minutes for an answer. */
                if (!there || now - (uint64_t)[[[g_open_requests objectForKey:key] objectForKey:@"sent"] longLongValue] > 300000) {
                    OpenAnswer(key, there ? "vMac-M on Windows did not answer." : OPEN_NOT_THERE);
                }
            }
        }
    }
    if (now - g_open_spooled >= 300) {
        g_open_spooled = now;
        @autoreleasepool {
            id names = [[Cls("NSFileManager") defaultManager] contentsOfDirectoryAtPath:OpenDir() error:NULL];
            NSUInteger i, n = [names count];
            for (i = 0; i < n && !g_open_job; i++) {
                id name = [names objectAtIndex:i];
                const char *s = CStr(name);
                size_t length = strlen(s);
                char ident[200];
                id file;
                if (![name hasSuffix:@".open"] || length < 6 || length - 5 >= sizeof(ident)) {
                    continue;
                }
                snprintf(ident, sizeof(ident), "%.*s", (int)(length - 5), s);
                file = [OpenDir() stringByAppendingPathComponent:name];
                if (!there) {
                    unlink(CStr(file));
                    OpenAnswer(Str(ident), OPEN_NOT_THERE);
                    continue;
                }
                TakeRequest(Str(ident), file);
            }
        }
    }
    if (!g_open_job && now - g_open_looked >= 1000) {
        g_open_looked = now;
        if ([g_open_mirrors count]) {
            @autoreleasepool {
                LookAtMirrors();
            }
        }
    }
    if (!g_open_job && (!g_open_cleaned || now - g_open_cleaned >= 3600000)) {
        g_open_cleaned = now ? now : 1;
        CleanMirrors();
    }
}

/* ------------------------------------------------------------------------------- the loop */

/* vMac-M went away, or another one of it begins: nothing is shared until it configures the agent. */
static void ForgetApp(void)
{
    g_configured = false;
    g_coherence = false;
    g_share_clipboard = false;
    g_notifications = false;
    g_dragdrop = false;
    g_picture_list = nil;
    g_pictures_again = 0;
    PicturesEnd();
    EndImport();
    EndExport();
}

static void Configure(Message *m)
{
    @autoreleasepool {
        bool clipboard = [[m->json objectForKey:@"clipboard"] boolValue];
        bool coherence = [[m->json objectForKey:@"coherence"] boolValue];
        bool notifications = [[m->json objectForKey:@"notifications"] boolValue];
        g_dragdrop = [[m->json objectForKey:@"dragdrop"] boolValue];
        id docker = [m->json objectForKey:@"dockerHost"];
        id shares = [m->json objectForKey:@"shares"];

        /* The folders Windows shares, as macOS has them: files in them open in Windows where they are. */
        g_shares = [shares isKindOfClass:Cls("NSArray")] ? shares : nil;

        g_configured = true;
        g_last_ping = NowMs();
        if (clipboard && !g_share_clipboard) {
            /* What macOS copied before is not Windows' to paste. */
            g_seen_change = [Pasteboard() changeCount];
            g_pending_change = -1;
            g_sent_shape = nil;
        }
        g_share_clipboard = clipboard;
        if (coherence != g_coherence) {
            g_coherence = coherence;
            g_last_windows_json = nil;
            g_last_cursor_hash = 0;
            g_cursor_known = false;
            if (coherence) {
                CheckWindows(true);
            }
        }
        if (notifications != g_notifications) {
            g_notifications = notifications;
            /* Windows learns anew what is on the screen. */
            g_last_notifications_json = nil;
            g_notifications_shown = notifications;
            g_last_notifications = 0;
        }
        if (docker && [docker length]) {
            SetDockerContext(CStr(docker));
        }
        Log("configured: clipboard %d, coherence %d, notifications %d", clipboard, coherence, notifications);
    }
}

static void Handle(Message *m)
{
    switch (m->type) {
    case MSG_HELLO:
        /*
         * vMac-M connected (again): it configures the agent after this. What the one before it
         * had is void, so that this one gets the windows and the notifications anew, also where
         * it follows the other within the 20 seconds a silent one counts as running.
         */
        ForgetApp();
        SendHello();
        break;
    case MSG_CONFIG: Configure(m); break;
    case MSG_CLIPBOARD: ReceiveClipboard(m); break;
    case MSG_ICON_REQUEST: SendIcon(m); break;
    case MSG_ACTIVATE: Activate(m); break;
    case MSG_CLOSE: case MSG_FRAME: case MSG_MINIMIZE: WindowAction(m); break;
    case MSG_QUIT_APP: QuitApp(m); break;
    case MSG_NOTIFICATION_ACTION: NotificationAction(m); break;
    case MSG_OPENED_IN_WINDOWS: OpenedInWindows(m); break;
    case MSG_DROP: Drop(m); break;
    case MSG_EXPORT: Export(m); break;
    case MSG_OPEN: OpenUrl(m); break;
    case MSG_PERMISSIONS: Permissions(m); break;
    case MSG_WINDOW_PICTURES: WindowPictures(m); break;
    case MSG_PING:
        g_last_ping = NowMs();
        SendJson(MSG_PONG, nil);
        break;
    default: break;
    }
}

/* Waits between rounds of the loop on the main run loop, where AppKit answers other programs for
 * the agent: what its writes to the pasteboard promised (Windows' text as UTF-16, for one), which
 * an app that pastes waits for. With nothing on the run loop, it returns at once: then it sleeps. */
static void Idle(double seconds)
{
    if (CFRunLoopRunInMode(kCFRunLoopDefaultMode, seconds, false) == kCFRunLoopRunFinished) {
        usleep((unsigned int)(seconds * 1000000));
    }
}

int main(int argc, char **argv)
{
    const char *home = getenv("HOME");
    uint64_t last_session_check = 0;
    bool on_console = false;

    if (argc > 1 && !strcmp(argv[1], "--trusted")) {
        /* CheckTrust()'s question, in a process of its own. */
        return AXIsProcessTrusted() ? 0 : 1;
    }
    g_self = argc > 0 && argv[0][0] == '/' ? argv[0] : NULL;
    if (argc > 1 && !strcmp(argv[1], "--version")) {
        snprintf(g_home, sizeof(g_home), "%s", "");
        write(1, AGENT_VERSION "\n", sizeof(AGENT_VERSION));
        return 0;
    }
    signal(SIGPIPE, SIG_IGN);
    snprintf(g_home, sizeof(g_home), "%s", home ? home : "/tmp");
    OpenLog();
    Log("vMac-M agent %s, uid %u", AGENT_VERSION, getuid());
    pthread_mutex_init(&g_queue_lock, NULL);
    pthread_mutex_init(&g_copy_lock, NULL);
    pthread_mutex_init(&g_pictures_lock, NULL);
    g_pid = getpid();
    g_apps = Dict();
    g_trusted_at_start = AXIsProcessTrusted();
    Log("Accessibility %s", g_trusted_at_start ? "allowed" : "not allowed");
    SetScrollDirection();

    /* No App Nap, and no throttled timers: the clipboard and windows are watched closely. */
    g_activity = [[Cls("NSProcessInfo") processInfo]
        beginActivityWithOptions:NSActivityUserInitiatedAllowingIdleSystemSleep
                          reason:@"vMac-M shares the clipboard and the windows with Windows"];

    for (;;) {
        @autoreleasepool {
            uint64_t now = NowMs();
            Message *m;

            if (now - last_session_check >= 1000) {
                last_session_check = now;
                on_console = OnConsole();
                if (!on_console && g_fd >= 0) {
                    /* Another person's session is at the screen: the port is theirs. */
                    ClosePort();
                } else if (on_console && g_fd < 0) {
                    if (OpenPort()) {
                        SendHello();
                    }
                }
            }
            if (g_port_broken && g_fd >= 0) {
                ClosePort();
            }
            while ((m = Dequeue())) {
                Handle(m);
                FreeMessage(m);
            }
            /* A message just handled set the time of the last ping or hello after `now` was read:
               the differences below are of times that never run backwards. */
            now = NowMs();
            if (g_fd >= 0) {
                if (!g_configured && now - g_last_hello >= 2000) {
                    SendHello();
                } else if (g_configured && now - g_last_ping > 20000) {
                    /* vMac-M stopped: until it answers again, nothing is shared. */
                    Log("vMac-M stopped answering");
                    ForgetApp();
                }
                CheckClipboard();
                CheckWindows(false);
                CheckMoves();
                CheckPictures();
                CheckCursor();
                CheckNotifications();
                CheckImport();
                CheckDrag();
            }
            if (on_console) {
                CheckTrust();
            }
            CheckOpen();
        }
        Idle(Moving(NowMs()) ? 0.008 : g_coherence ? 0.02 : 0.05);
    }
    return 0;
}
