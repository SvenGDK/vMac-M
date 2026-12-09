// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

/*
 * vMac-M's agent in macOS. It runs in the session of the person at the screen (a LaunchAgent) and
 * talks to vMac-M on Windows through the VM's serial port com.vmac-m.agent, which macOS shows as
 * /dev/cu.com.vmac-m.agent. It shares the clipboard both ways, tells vMac-M where macOS's windows
 * are, so Windows can show each in a window of its own (Coherence), and acts on macOS's windows
 * for it. It also points Docker's command line at the Docker of Windows where vMac-M offers it.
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
    MSG_MINIMIZE = 17,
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
    if (slot >= 0 && now - g_titles[slot].at < 1000) {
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
 *   it is resized.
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
    Log("the window server tells corner radii: %s, the parts of windows that take the mouse: %s, "
        "changes of the pointer's look: %s",
        g_server.connection && g_server.query && g_server.windows && g_server.advance && g_server.radii ? "yes" : "no",
        g_server.connection && g_server.shape && g_server.bounds ? "yes" : "no",
        g_server.cursor_seed ? "yes" : "no");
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
    LookUpServer();
    if (g_server.connection && g_server.query && g_server.windows && g_server.advance && g_server.radii) {
        id ids = [Cls("NSArray") arrayWithObject:Num(wid)];
        CFTypeRef q = g_server.query(g_server.connection(), (__bridge CFArrayRef)ids, 0);
        CFTypeRef it = q ? g_server.windows(q) : NULL;
        if (it && g_server.advance(it)) {
            CFArrayRef radii = g_server.radii(it); /* ours to release */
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
        bool trusted = AXIsProcessTrusted();
        CFIndex i, n = list ? CFArrayGetCount(list) : 0;
        for (i = 0; i < n; i++) {
            CFDictionaryRef w = CFArrayGetValueAtIndex(list, i);
            CFDictionaryRef bounds = CFDictionaryGetValue(w, CFSTR("kCGWindowBounds"));
            CGRect r;
            pid_t pid = (pid_t)DictNumber(w, CFSTR("kCGWindowOwnerPID"));
            if (!bounds || !CGRectMakeWithDictionaryRepresentation(bounds, &r) ||
                r.size.width < 1 || r.size.height < 1) {
                continue;
            }
            /* A window above the apps' (a menu, an alert, a dialog of the system) holds its shadow,
               over macOS's desktop: vMac-M shows what it holds alone, which the window server
               knows, else Accessibility. The menu bar's levels and the pointer's are left as they
               are. */
            long long layer = (long long)DictNumber(w, CFSTR("kCGWindowLayer"));
            CGWindowID wid = (CGWindowID)DictNumber(w, CFSTR("kCGWindowNumber"));
            CGRect whole = r, inner;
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
            [e setObject:Num((long long)DictNumber(w, CFSTR("kCGWindowLayer"))) forKey:@"layer"];
            [e setObject:Dbl(DictNumber(w, CFSTR("kCGWindowAlpha"))) forKey:@"alpha"];
            [windows addObject:e];
        }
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

static void SendIcon(Message *m)
{
    @autoreleasepool {
        pid_t pid = (pid_t)[[m->json objectForKey:@"pid"] longLongValue];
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

/* ------------------------------------------------------------------------------- the loop */

static void Configure(Message *m)
{
    @autoreleasepool {
        bool clipboard = [[m->json objectForKey:@"clipboard"] boolValue];
        bool coherence = [[m->json objectForKey:@"coherence"] boolValue];
        id docker = [m->json objectForKey:@"dockerHost"];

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
        if (docker && [docker length]) {
            SetDockerContext(CStr(docker));
        }
        Log("configured: clipboard %d, coherence %d", clipboard, coherence);
    }
}

static void Handle(Message *m)
{
    switch (m->type) {
    case MSG_HELLO:
        /* vMac-M connected (again): it configures the agent after this. */
        g_configured = false;
        SendHello();
        break;
    case MSG_CONFIG: Configure(m); break;
    case MSG_CLIPBOARD: ReceiveClipboard(m); break;
    case MSG_ICON_REQUEST: SendIcon(m); break;
    case MSG_ACTIVATE: Activate(m); break;
    case MSG_CLOSE: case MSG_FRAME: case MSG_MINIMIZE: WindowAction(m); break;
    case MSG_QUIT_APP: QuitApp(m); break;
    case MSG_OPEN: OpenUrl(m); break;
    case MSG_PERMISSIONS: Permissions(m); break;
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
                    g_configured = false;
                    g_coherence = false;
                    g_share_clipboard = false;
                }
                CheckClipboard();
                CheckWindows(false);
                CheckCursor();
            }
            if (on_console) {
                CheckTrust();
            }
        }
        Idle(g_coherence ? 0.02 : 0.05);
    }
    return 0;
}
