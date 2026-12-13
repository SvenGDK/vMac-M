// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

/*
 * vMac-M Windows: the pictures of macOS's windows, one by one, for Coherence.
 *
 * Without this program Coherence cuts each window out of the picture of macOS's whole screen: what
 * lies over a window there shows in it, and its shadow and its round corners carry macOS's desktop.
 * With it, each window has a picture of its own, whole, with its alpha and macOS's shadow. macOS's
 * window server draws that picture into an IOSurface each time the window changes (SkyLight's window
 * stream), and this program hands the surface to vMac-M's graphics driver, which has Windows show it.
 * The pixels stay on the graphics card: this program reads one picture for each kind of shadow, to
 * learn where a window lies in its picture, and no other.
 *
 * The pictures are in the colours of macOS's display: sRGB, or Display P3 where Windows shows more
 * colours than sRGB, and past white too where it shows a brighter picture (HDR). The driver turns
 * them into those of the screen each window lies on in Windows.
 *
 * macOS allows this only to a program the person let record the screen (System Settings, Privacy &
 * Security, Screen & System Audio Recording). It is an app of its own for that, with nothing in the
 * Dock and no window: macOS lists apps there, and the permission is for this alone. vMac-M's agent
 * tells it what to do, through launchd, which starts it at the agent's first message
 * (com.vmac-m.windows). Without the permission, or without one of the calls, it says so, and
 * Coherence goes on as before.
 *
 * The agent says which windows Windows shows, each with a name, a random number that vMac-M on
 * Windows picked: the driver takes a picture only under a name vMac-M made a surface for. The
 * program tells the agent of no picture's contents, but for whether a window is opaque all over.
 *
 * A picture of a window costs the window server a second drawing of it, about as long as the screen's
 * own. So a window that nothing covers and that is opaque all over rests: Windows draws it from the
 * screen's picture, and this program takes none of it until vMac-M wants one again.
 */

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/* ------------------------------------------------------------------ what it uses of macOS */

typedef const void *CFTypeRef;
typedef const struct __CFDictionary *CFDictionaryRef;
typedef const struct __CFString *CFStringRef;
typedef const struct __CFAllocator *CFAllocatorRef;
typedef struct __IOSurface *IOSurfaceRef;
typedef struct CGColorSpace *CGColorSpaceRef;
typedef struct { double x, y; } CGPoint;
typedef struct { double width, height; } CGSize;
typedef struct { CGPoint origin; CGSize size; } CGRect;
typedef struct { long version; const void *f[5]; } CFCallBacks6;
typedef void *dispatch_queue_t;
typedef void *dispatch_semaphore_t;
typedef void *xpc_object_t;
typedef void *xpc_connection_t;
typedef uint32_t io_object_t;

CFDictionaryRef CFDictionaryCreate(CFAllocatorRef a, const void **keys, const void **values, long n,
                                   const void *key_calls, const void *value_calls);
CFTypeRef CFNumberCreate(CFAllocatorRef a, long type, const void *value);
CFStringRef CFStringCreateWithCString(CFAllocatorRef a, const char *text, uint32_t encoding);
void CFRelease(CFTypeRef cf);
extern const CFCallBacks6 kCFTypeDictionaryKeyCallBacks, kCFTypeDictionaryValueCallBacks;

bool CGPreflightScreenCaptureAccess(void);
bool CGRequestScreenCaptureAccess(void);
CGColorSpaceRef CGDisplayCopyColorSpace(uint32_t display);
bool CGColorSpaceIsWideGamutRGB(CGColorSpaceRef space);
extern const CFStringRef kCGDisplayStreamShowCursor;
extern const void *const kCFBooleanFalse, *const kCFBooleanTrue;
uint32_t CGMainDisplayID(void);
int CGDisplayHideCursor(uint32_t display);
int CGDisplayShowCursor(uint32_t display);
typedef struct CGDisplayMode *CGDisplayModeRef;
CGDisplayModeRef CGDisplayCopyDisplayMode(uint32_t display);
size_t CGDisplayModeGetPixelWidth(CGDisplayModeRef mode);
size_t CGDisplayModeGetWidth(CGDisplayModeRef mode);
void CGDisplayModeRelease(CGDisplayModeRef mode);

uint32_t IOSurfaceGetID(IOSurfaceRef s);
size_t IOSurfaceGetWidth(IOSurfaceRef s);
size_t IOSurfaceGetHeight(IOSurfaceRef s);
size_t IOSurfaceGetBytesPerRow(IOSurfaceRef s);
uint32_t IOSurfaceGetPixelFormat(IOSurfaceRef s);
void *IOSurfaceGetBaseAddress(IOSurfaceRef s);
int IOSurfaceLock(IOSurfaceRef s, uint32_t options, uint32_t *seed);
int IOSurfaceUnlock(IOSurfaceRef s, uint32_t options, uint32_t *seed);

void *IOServiceMatching(const char *name);
io_object_t IOServiceGetMatchingService(uint32_t port, void *matching);
int IOServiceOpen(io_object_t service, uint32_t task, uint32_t type, uint32_t *connect);
int IOServiceClose(uint32_t connect);
int IOObjectRelease(io_object_t object);
int IOConnectCallScalarMethod(uint32_t connect, uint32_t selector, const uint64_t *in, uint32_t n,
                              uint64_t *out, uint32_t *m);
extern uint32_t mach_task_self_;

/* Metal, through the Objective-C runtime */
typedef void *Object;
Object MTLCreateSystemDefaultDevice(void);
Object objc_getClass(const char *name);
Object sel_registerName(const char *name);
void objc_msgSend(void);
void objc_release(Object o);
Object objc_autoreleasePoolPush(void);
void objc_autoreleasePoolPop(Object pool);

extern struct { char opaque; } _dispatch_queue_attr_concurrent, _dispatch_main_q;
dispatch_queue_t dispatch_queue_create(const char *label, void *attr);
dispatch_queue_t dispatch_queue_create_with_target(const char *label, void *attr, dispatch_queue_t on)
    __asm("_dispatch_queue_create_with_target$V2");
void dispatch_async(dispatch_queue_t q, void (^block)(void));
void dispatch_sync(dispatch_queue_t q, void (^block)(void));
void dispatch_after(uint64_t when, dispatch_queue_t q, void (^block)(void));
uint64_t dispatch_time(uint64_t from, int64_t ns);
void dispatch_release(void *object);
dispatch_semaphore_t dispatch_semaphore_create(long n);
long dispatch_semaphore_wait(dispatch_semaphore_t s, uint64_t until);
long dispatch_semaphore_signal(dispatch_semaphore_t s);
void dispatch_main(void) __attribute__((noreturn));

extern struct { char opaque; } _xpc_type_connection, _xpc_type_dictionary;
xpc_connection_t xpc_connection_create_mach_service(const char *name, dispatch_queue_t q, uint64_t flags);
void xpc_connection_set_event_handler(xpc_connection_t c, void (^handler)(xpc_object_t event));
void xpc_connection_resume(xpc_connection_t c);
void xpc_connection_cancel(xpc_connection_t c);
uint32_t xpc_connection_get_euid(xpc_connection_t c);
void xpc_connection_send_message(xpc_connection_t c, xpc_object_t m);
const void *xpc_get_type(xpc_object_t o);
xpc_object_t xpc_retain(xpc_object_t o);
void xpc_release(xpc_object_t o);
xpc_object_t xpc_dictionary_create(const char *const *keys, const xpc_object_t *values, size_t n);
bool xpc_dictionary_get_bool(xpc_object_t d, const char *key);
xpc_object_t xpc_dictionary_get_value(xpc_object_t d, const char *key);
void xpc_dictionary_set_bool(xpc_object_t d, const char *key, bool v);
void xpc_dictionary_set_value(xpc_object_t d, const char *key, xpc_object_t v);
xpc_object_t xpc_array_create(const xpc_object_t *values, size_t n);
size_t xpc_array_get_count(xpc_object_t a);
uint64_t xpc_array_get_uint64(xpc_object_t a, size_t i);
void xpc_array_set_uint64(xpc_object_t a, size_t i, uint64_t v);

void *dlopen(const char *path, int mode);
void *dlsym(void *handle, const char *name);
void exit(int code) __attribute__((noreturn));
uint32_t geteuid(void);
uint64_t clock_gettime_nsec_np(int clock);
int dprintf(int fd, const char *fmt, ...) __attribute__((format(printf, 2, 3)));

#define RTLD_NOW 2
#define NSEC_PER_SEC 1000000000ll
#define CLOCK_UPTIME_RAW 8
#define DISPATCH_TIME_NOW 0ull
#define DISPATCH_TIME_FOREVER (~0ull)
#define XPC_LISTENER 1ull
#define XPC_ARRAY_APPEND ((size_t)-1)
#define SURFACE_READ_ONLY 1u
#define BGRA 0x42475241u /* 'BGRA': 8 bits a colour */
#define HALVES 0x52476841u /* 'RGhA': 16-bit floats, of a picture that goes past white */

/* vMac-M's graphics driver (Reims): its user client's calls that this program makes. */
#define DRIVER_CLASS "RgfxAccelerator"
#define DRIVER_CLIENT 0x52474658u   /* 'RGFX' */
#define DRIVER_FEATURES 3u
#define DRIVER_WINDOW_PRESENT 28u
#define DRIVER_HAS_WINDOWS (1ull << 23)
/* The colours of a picture, the last word of the call. */
#define COLOURS_SRGB 0u
#define COLOURS_DISPLAY_P3 1u
/* What it answers a picture: taken, refused, or for a name Windows has no surface for. */
#define STATUS_OK 0u
#define STATUS_NOT_FOUND 4u

#define Log(...) dprintf(2, __VA_ARGS__)

/* ------------------------------------------------------------------ the window server */

typedef void (^Frames)(int status, uint64_t time, IOSurfaceRef surface, CFTypeRef update);

/* SkyLight's calls, looked up by name: a macOS without one of them has no pictures of windows here. */
static struct {
    int (*connection)(void);
    CFTypeRef (*stream)(uint32_t window, uint32_t options, CFDictionaryRef how, dispatch_queue_t q, Frames frames);
    int (*start)(CFTypeRef stream);
    int (*stop)(CFTypeRef stream);
    int (*bounds)(int connection, uint32_t window, CGRect *r);
    int (*shadow)(int connection, uint32_t window, float *spread, float *density, int *x, int *y, int *flags);
    int (*property)(int connection, int of, CFStringRef name, CFTypeRef value);
    float (*headroom)(uint32_t display);
} g_server;

/* The stream's option for the window with its shadow around it */
#define WITH_SHADOW 1u
/* and for what of the window lies past the screen's edges, which is clear without it (macOS 27.2.1) */
#define BEYOND_SCREEN 0x800u
/* and for a picture in halves, where 8 bits a colour are cut at white (macOS 27.2.1) */
#define IN_HALVES 0x200000u
/* A stream's word on a picture: here it is. Others say that the window did not change, or has none. */
#define FRAME_COMPLETE 0
/* The stream has ended: its last call. */
#define FRAME_STOPPED 3

static bool LookUpServer(void)
{
    void *lib = dlopen("/System/Library/PrivateFrameworks/SkyLight.framework/SkyLight", RTLD_NOW);

    if (!lib) {
        return false;
    }
    g_server.connection = (int (*)(void))dlsym(lib, "SLSMainConnectionID");
    g_server.stream = (CFTypeRef (*)(uint32_t, uint32_t, CFDictionaryRef, dispatch_queue_t, Frames))
        dlsym(lib, "SLSHWCaptureStreamCreateWithWindow");
    g_server.start = (int (*)(CFTypeRef))dlsym(lib, "SLDisplayStreamStart");
    g_server.stop = (int (*)(CFTypeRef))dlsym(lib, "SLDisplayStreamStop");
    g_server.bounds = (int (*)(int, uint32_t, CGRect *))dlsym(lib, "SLSGetWindowBounds");
    g_server.shadow = (int (*)(int, uint32_t, float *, float *, int *, int *, int *))
        dlsym(lib, "SLSGetWindowShadowAndRimParameters");
    g_server.property = (int (*)(int, int, CFStringRef, CFTypeRef))dlsym(lib, "SLSSetConnectionProperty");
    g_server.headroom = (float (*)(uint32_t))dlsym(lib, "SLSDisplayGetPotentialHeadroom");
    return g_server.connection && g_server.stream && g_server.start && g_server.stop && g_server.bounds;
}

/* ------------------------------------------------------------------ the pictures' colours */

/* What macOS's display shows: more colours than sRGB, and brighter than white. */
struct colours { bool wide, bright; };

static struct colours DisplayColours(void)
{
    uint32_t display = CGMainDisplayID();
    CGColorSpaceRef space = CGDisplayCopyColorSpace(display);
    struct colours c = { space && CGColorSpaceIsWideGamutRGB(space), false };

    if (space) {
        CFRelease(space);
    }
    c.bright = c.wide && g_server.headroom && g_server.headroom(display) > 1.0f;
    return c;
}

/*
 * A stream's options for pictures in the colours @c, which are the display's without a word: those it shows, and, where
 * asked for, as bright as it shows them. macOS's pointer is not in them: Windows draws its own. They hold numbers alone,
 * as macOS hands them to its recording service for another app's window, which takes no colour space (macOS 27.2.1).
 */
static CFDictionaryRef StreamOptions(struct colours c)
{
    int range = 2; /* as bright as this display shows it */
    const void *keys[2] = { kCGDisplayStreamShowCursor,
        CFStringCreateWithCString(NULL, "DynamicRangeMode", 0x08000100 /* UTF-8 */) };
    const void *values[2] = { kCFBooleanFalse, CFNumberCreate(NULL, 9 /* kCFNumberIntType */, &range) };
    CFDictionaryRef how = CFDictionaryCreate(NULL, keys, values, c.bright ? 2 : 1, &kCFTypeDictionaryKeyCallBacks,
                                             &kCFTypeDictionaryValueCallBacks);

    CFRelease(keys[1]);
    CFRelease(values[1]);
    return how;
}

/* Whether a picture's pixels are of a format the stream gives: 8 bits a colour, or halves. */
static bool IsPicture(IOSurfaceRef s)
{
    return IOSurfaceGetPixelFormat(s) == BGRA || IOSurfaceGetPixelFormat(s) == HALVES;
}

/* The alpha of pixel @i of a @row of a picture, 0 to 255 */
static int AlphaOf(const uint8_t *row, size_t i, bool halves)
{
    int bits, exponent;

    if (!halves) {
        return row[i * 4 + 3];
    }
    bits = row[i * 8 + 6] | row[i * 8 + 7] << 8;
    exponent = bits >> 10 & 31;
    if (bits & 0x8000 || !exponent) {
        return 0;
    }
    return exponent >= 15 ? 255 : (255 * (1024 + (bits & 1023)) + (1 << (24 - exponent))) >> (25 - exponent);
}

/* ------------------------------------------------------------------ where a window lies in its picture */

/*
 * The shadow is as wide on the left as on the right, and as much is added above and below together;
 * but it falls: less of it lies above the window than below. How much less goes by the kind of the
 * shadow, and the window server tells that for some windows only. So the first picture of each kind
 * is read: where the window itself is opaque at its left edge, its first opaque row is its top edge.
 * A kind no opaque window showed yet goes by the shadow's own numbers: macOS draws the shadow of a
 * window behind at four tenths of the one in front.
 */
struct kind { int margin, spread, fall, top; };
static struct kind g_kinds[32];
static int g_nkinds;
static dispatch_queue_t g_kinds_queue;

/* As far as a round corner reaches, in pixels of a display with two for a point */
#define CORNER 72

/* The reach of a shadow as macOS draws it, in spreads */
#define REACH 1.7
#define BEHIND 0.4

static int Rounded(double v) { return (int)(v + 0.5); }

/* The first row of the window in a picture with @margin of shadow at its sides, read from its pixels; -1 where
 * the window is not opaque there. */
static int TopOf(IOSurfaceRef s, int margin)
{
    size_t w = IOSurfaceGetWidth(s), h = IOSurfaceGetHeight(s), row = IOSurfaceGetBytesPerRow(s);
    const uint8_t *p;
    bool halves = IOSurfaceGetPixelFormat(s) == HALVES;
    int top = -1;

    if (!IsPicture(s) || IOSurfaceLock(s, SURFACE_READ_ONLY, NULL)) {
        return -1;
    }
    p = IOSurfaceGetBaseAddress(s);
    if (p && (size_t)margin + 1 < w) {
        const uint8_t *middle = p + h / 2 * row;
        /* opaque from its first column on, and not before */
        if (AlphaOf(middle, (size_t)margin, halves) >= 250 &&
            (margin == 0 || AlphaOf(middle, (size_t)margin - 1, halves) < 250)) {
            size_t y;
            for (y = 0; y < h / 2; y++) {
                if (AlphaOf(p + y * row, w / 2, halves) >= 250) {
                    top = (int)y;
                    break;
                }
            }
        }
    }
    IOSurfaceUnlock(s, SURFACE_READ_ONLY, NULL);
    return top;
}

/* How much of a picture with @margin of shadow at the sides lies above the window. */
static int Above(uint32_t wid, IOSurfaceRef s, int margin, double scale)
{
    float spread = 0, density = 0;
    int x = 0, fall = 0, flags = 0, top;
    __block int known = -1;
    struct kind kind;

    if (margin <= 0) {
        return 0;
    }
    if (g_server.shadow) {
        g_server.shadow(g_server.connection(), wid, &spread, &density, &x, &fall, &flags);
    }
    kind.margin = margin;
    kind.spread = Rounded(spread * 100 * scale);
    kind.fall = Rounded(fall * scale);
    dispatch_sync(g_kinds_queue, ^{
        int i;
        for (i = 0; i < g_nkinds; i++) {
            if (g_kinds[i].margin == kind.margin && g_kinds[i].spread == kind.spread && g_kinds[i].fall == kind.fall) {
                known = g_kinds[i].top;
            }
        }
    });
    if (known >= 0) {
        return known;
    }
    top = TopOf(s, margin);
    if (top >= 0 && top <= margin) {
        dispatch_sync(g_kinds_queue, ^{
            if (g_nkinds < (int)(sizeof(g_kinds) / sizeof(g_kinds[0]))) {
                g_kinds[g_nkinds] = kind;
                g_kinds[g_nkinds].top = top;
                g_nkinds++;
            }
        });
        return top;
    }
    top = margin - Rounded(fall * scale * (margin < 0.8 * REACH * spread * scale ? BEHIND : 1));
    return top < 0 ? 0 : top > margin ? margin : top;
}

/*
 * Whether the window in a picture, its frame at @x, @y with @w by @h pixels, is opaque all over: read at every
 * eighth pixel each way, and not near its corners, which are round. A part that is not is larger than that:
 * a window's background, or a panel in it.
 */
static bool Solid(IOSurfaceRef s, int x, int y, int w, int h)
{
    size_t row = IOSurfaceGetBytesPerRow(s);
    const uint8_t *p;
    bool solid = true, halves = IOSurfaceGetPixelFormat(s) == HALVES;
    int i, j;

    if (!IsPicture(s) || (size_t)(x + w) > IOSurfaceGetWidth(s) ||
        (size_t)(y + h) > IOSurfaceGetHeight(s) || IOSurfaceLock(s, SURFACE_READ_ONLY, NULL)) {
        return false;
    }
    p = IOSurfaceGetBaseAddress(s);
    for (j = 4; p && solid && j < h; j += 8) {
        bool by_row = j < CORNER || j >= h - CORNER;
        for (i = 4; i < w; i += 8) {
            if (by_row && (i < CORNER || i >= w - CORNER)) {
                continue;
            }
            if (AlphaOf(p + (size_t)(y + j) * row, (size_t)(x + i), halves) < 254) {
                solid = false;
                break;
            }
        }
    }
    IOSurfaceUnlock(s, SURFACE_READ_ONLY, NULL);
    return p && solid;
}

/* ------------------------------------------------------------------ the pictures' textures */

/*
 * The driver shows a picture from a Metal texture over its surface, of any process of macOS. The window
 * server lets go of its own as soon as it has drawn the picture, before this program hears of it, so the
 * program holds one over each surface of a stream, which draws into a few of them in turn.
 */
#define HELD 6

struct held {
    IOSurfaceRef surface;       /* kept by the texture */
    Object texture;
    uint64_t used;
};

#define BGRA8 80ul              /* MTLPixelFormatBGRA8Unorm */
#define RGBA16F 115ul           /* MTLPixelFormatRGBA16Float */
#define SHADER_READ 1ul         /* MTLTextureUsageShaderRead */
#define SHARED 0ul              /* MTLStorageModeShared */

static Object g_device;
static struct { Object descriptor, with, usage, storage, texture; } g_calls;

static bool OpenMetal(void)
{
    g_device = MTLCreateSystemDefaultDevice();
    g_calls.descriptor = objc_getClass("MTLTextureDescriptor");
    g_calls.with = sel_registerName("texture2DDescriptorWithPixelFormat:width:height:mipmapped:");
    g_calls.usage = sel_registerName("setUsage:");
    g_calls.storage = sel_registerName("setStorageMode:");
    g_calls.texture = sel_registerName("newTextureWithDescriptor:iosurface:plane:");
    return g_device && g_calls.descriptor;
}

static void LetGo(struct held *held, size_t n)
{
    size_t i;

    for (i = 0; i < n; i++) {
        if (held[i].texture) {
            objc_release(held[i].texture);
        }
        held[i].surface = NULL;
        held[i].texture = NULL;
    }
}

/* Holds a texture over @s among the @HELD of @held, in place of the one not used for the longest time; @now counts
 * the uses. False where there is none to have. */
static bool Hold(struct held *held, IOSurfaceRef s, uint64_t now)
{
    struct held *oldest = held;
    Object pool, how;
    size_t i;

    for (i = 0; i < HELD; i++) {
        if (held[i].texture && held[i].surface == s) {
            held[i].used = now;
            return true;
        }
        if (held[i].used < oldest->used) {
            oldest = &held[i];
        }
    }
    LetGo(oldest, 1);
    if (!IsPicture(s)) {
        return false;
    }
    pool = objc_autoreleasePoolPush();
    how = ((Object (*)(Object, Object, unsigned long, unsigned long, unsigned long, bool))objc_msgSend)(
        g_calls.descriptor, g_calls.with, IOSurfaceGetPixelFormat(s) == HALVES ? RGBA16F : BGRA8, IOSurfaceGetWidth(s),
        IOSurfaceGetHeight(s), false);
    ((void (*)(Object, Object, unsigned long))objc_msgSend)(how, g_calls.usage, SHADER_READ);
    ((void (*)(Object, Object, unsigned long))objc_msgSend)(how, g_calls.storage, SHARED);
    oldest->texture = ((Object (*)(Object, Object, Object, IOSurfaceRef, unsigned long))objc_msgSend)(
        g_device, g_calls.texture, how, s, 0);
    oldest->surface = s;
    oldest->used = now;
    objc_autoreleasePoolPop(pool);
    return oldest->texture != NULL;
}

/* ------------------------------------------------------------------ the windows shown */

/* One stream of a window's. The window server calls it a last time once it has ended (FRAME_STOPPED): a moment after it
 * was told to, or by itself as the window closed. It is let go of two seconds after it was told to. */
struct stream {
    CFTypeRef ref;
    struct window *of;
    unsigned colours;           /* COLOURS_*, of its pictures */
    bool stopped, ended;        /* on the window's queue: it was told to end; its last call came */
};

struct window {
    struct window *next;
    uint32_t wid;
    uint64_t name;
    struct stream *stream;      /* NULL while it rests */
    dispatch_queue_t queue;     /* its pictures', one after the other */
    int width, height;          /* of its frame in the last picture, in pixels */
    int x, y;                   /* and where that lay in it */
    IOSurfaceRef last;          /* that picture, one of those held */
    unsigned looks;             /* counts the times it has to be looked at whether the window is opaque */
    bool fresh;                 /* its stream began anew, and no picture came since */
    struct held held[HELD];     /* the textures over its latest pictures' surfaces */
    uint64_t pictures;          /* how many came */
    int margin;                 /* of the last picture that fit the window's size */
    double scale;               /* its pixels for a point of macOS */
    bool wanted, rests;         /* while a list of the agent's is compared */
    bool ended;                 /* on its queue: it takes no more pictures */
    bool gone;                  /* on its queue: it goes with the last of what uses it */
    int uses;                   /* on its queue: the streams not over, and the looks still to come */
};

/* Beside a window's number in the agent's list: its pictures rest. */
#define RESTS (1ull << 32)

/* The windows, and the program's talk with the agent: on this queue alone. */
static dispatch_queue_t g_queue;
static struct window *g_windows;
static xpc_connection_t g_agent;
static uint32_t g_driver;
static bool g_allowed, g_able;
/* The colours the pictures are taken in, and the streams' options for them. */
static struct colours g_colours;
static CFDictionaryRef g_how;
/* Each picture waits in the driver until Windows has it. The driver has 32 places for all of macOS that wait: this
 * program takes a quarter of them at most. */
static dispatch_semaphore_t g_places;
static dispatch_queue_t g_pictures;
/* The driver refused a picture: told in the log, once. */
static bool g_refused;

static void Tell(const char *what, const uint64_t *names, size_t n);
static void TakeColours(void);

#ifdef VMAC_WINDOWS_TEST
/* A test program's, which shows windows of its own: macOS lets every program take pictures of those. */
void WindowsTestPicture(uint64_t name, IOSurfaceRef s, int x, int y, int w, int h);
#endif

/* Hands the driver a picture of the window @name in the @colours, or, with no surface, says it has none; its answer. */
static uint32_t Present(uint64_t name, IOSurfaceRef s, int x, int y, int w, int h, unsigned colours)
{
    uint64_t in[7] = { name, s ? IOSurfaceGetID(s) : 0, (uint64_t)x, (uint64_t)y, (uint64_t)w, (uint64_t)h, colours };
    uint64_t out = STATUS_OK;
    uint32_t n = 1;
    int r;

    dispatch_semaphore_wait(g_places, DISPATCH_TIME_FOREVER);
    r = IOConnectCallScalarMethod(g_driver, DRIVER_WINDOW_PRESENT, in, 7, &out, &n);
    dispatch_semaphore_signal(g_places);
    if ((r || (out != STATUS_OK && out != STATUS_NOT_FOUND)) && !__atomic_exchange_n(&g_refused, true, __ATOMIC_RELAXED)) {
        Log("vMac-M Windows: the driver refused a picture of %d by %d pixels: %#x, status %llu\n", w, h, (unsigned)r,
            (unsigned long long)out);
    }
    return r ? STATUS_OK : (uint32_t)out;
}

/* A window that Windows shows no more goes with the last of what uses it: on its queue, as the last thing there. */
static void FreeUnused(struct window *w)
{
    if (w->gone && !w->uses) {
        dispatch_release(w->queue);
        __builtin_free(w);
    }
}

/*
 * Looks whether the window is opaque all over, and tells the agent: a moment after its stream began anew, or after
 * it took another size, as reading a picture has the graphics card bring all of it into macOS's memory. On the
 * window's queue.
 */
static void LookLater(struct window *w, IOSurfaceRef s, int x, int y, int width, int height)
{
    bool again = w->fresh || width != w->width || height != w->height;

    w->x = x;
    w->y = y;
    w->width = width;
    w->height = height;
    w->last = s;
    if (!again) {
        return;
    }
    w->fresh = false;
    unsigned look = ++w->looks;
    w->uses++;
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, NSEC_PER_SEC / 5), w->queue, ^{
        if (!w->gone && look == w->looks && w->last) {
            uint64_t name = w->name;
            bool solid = Solid(w->last, w->x, w->y, w->width, w->height);
            dispatch_async(g_queue, ^{ Tell(solid ? "solid" : "clear", &name, 1); });
        }
        w->uses--;
        FreeUnused(w);
    });
}

/* The pixels macOS's main display has for a point, which is the one Windows shows: 1, 2 or 3. */
static int DisplayScale(void)
{
    CGDisplayModeRef mode = CGDisplayCopyDisplayMode(CGMainDisplayID());
    size_t across = mode ? CGDisplayModeGetWidth(mode) : 0;
    int scale = across ? Rounded((double)CGDisplayModeGetPixelWidth(mode) / across) : 1;

    if (mode) {
        CGDisplayModeRelease(mode);
    }
    return scale < 1 ? 1 : scale > 3 ? 3 : scale;
}

/* How wide the shadow at the sides of a picture of @pw by @ph pixels is, whose window has the size @s in points: -1
 * where the two do not fit at @scale pixels a point. As much shadow is added above and below together. */
static int MarginAt(int scale, int pw, int ph, CGSize s)
{
    int across = pw - Rounded(s.width * scale), down = ph - Rounded(s.height * scale);

    return across >= 0 && across == down && across % 2 == 0 ? across / 2 : -1;
}

/*
 * The display may come to show other colours, as macOS's screen goes to another screen of Windows', or as its HDR is
 * turned on: each window then changes, so the next picture of any tells. Half a second apart at most.
 */
static void LookAtColours(void)
{
    static uint64_t looked;
    uint64_t now = clock_gettime_nsec_np(CLOCK_UPTIME_RAW), last = __atomic_load_n(&looked, __ATOMIC_RELAXED);

    if (now - last > NSEC_PER_SEC / 2 &&
        __atomic_compare_exchange_n(&looked, &last, now, false, __ATOMIC_RELAXED, __ATOMIC_RELAXED)) {
        dispatch_async(g_queue, ^{ TakeColours(); });
    }
}

/* A picture of the window: where the window lies in it goes by the size macOS has for the window now. In a
 * resize the picture may be of the size before: the shadow is as wide as it was then. */
static void Picture(struct window *w, IOSurfaceRef s, unsigned colours)
{
    int pw = (int)IOSurfaceGetWidth(s), ph = (int)IOSurfaceGetHeight(s), margin = w->margin, above;
    uint64_t name = w->name;
    CGRect b = { { 0, 0 }, { 0, 0 } };

    if (!g_server.bounds(g_server.connection(), w->wid, &b) && b.size.width >= 1 && b.size.height >= 1) {
        /* The display's scale first: a square window's picture fits another too. */
        int scale = DisplayScale(), fits = MarginAt(scale, pw, ph, b.size), other;
        for (other = 1; other <= 3 && fits < 0; other++) {
            fits = MarginAt(other, pw, ph, b.size);
            scale = other;
        }
        if (fits >= 0) {
            w->margin = margin = fits;
            w->scale = scale;
        }
    }
    if (margin < 0 || pw <= 2 * margin || ph <= 2 * margin) {
        return; /* no picture whose place is known came yet: the next one tells */
    }
    above = Above(w->wid, s, margin, w->scale);
#ifdef VMAC_WINDOWS_TEST
    WindowsTestPicture(name, s, margin, above, pw - 2 * margin, ph - 2 * margin);
#endif
    LookAtColours();
    if (!Hold(w->held, s, ++w->pictures)) {
        return;
    }
    LookLater(w, s, margin, above, pw - 2 * margin, ph - 2 * margin);
    if (Present(name, s, margin, above, pw - 2 * margin, ph - 2 * margin, colours) == STATUS_NOT_FOUND) {
        /* Windows closed the surface: its list comes, or the agent's connection ends. */
        w->ended = true;
    }
}

/* Lets go of a stream that was told to end: on its window's queue. Without its last call, the little it holds stays. */
static void StreamOver(struct stream *s)
{
    struct window *w = s->of;

    CFRelease(s->ref);
    if (s->ended) {
        __builtin_free(s);
    }
    w->uses--;
    FreeUnused(w);
}

/* The window server draws the window for this program no more; the driver keeps the last picture. */
static void StopStream(struct window *w)
{
    struct stream *s = w->stream;

    if (!s) {
        return;
    }
    w->stream = NULL;
    dispatch_async(w->queue, ^{
        s->stopped = true;
        w->last = NULL;
        LetGo(w->held, HELD);
    });
    g_server.stop(s->ref);
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 2 * NSEC_PER_SEC), w->queue, ^{ StreamOver(s); });
}

/* Has the window server draw the window for this program from now on, at each of its changes. False for a window that
 * closed meanwhile, or one macOS keeps to itself. */
static bool StartStream(struct window *w)
{
    struct stream *s = __builtin_calloc(1, sizeof(*s));

    if (!s) {
        return false;
    }
    s->of = w;
    s->colours = g_colours.wide ? COLOURS_DISPLAY_P3 : COLOURS_SRGB;
    s->ref = g_server.stream(w->wid, WITH_SHADOW | BEYOND_SCREEN | (g_colours.bright ? IN_HALVES : 0), g_how, w->queue,
        ^(int status, uint64_t time, IOSurfaceRef surface, CFTypeRef update) {
            (void)time;
            (void)update;
            if (status == FRAME_STOPPED) {
                s->ended = true;
            } else if (status == FRAME_COMPLETE && surface && !s->stopped && !w->ended) {
                Picture(w, surface, s->colours);
            }
        });
    if (!s->ref) {
        __builtin_free(s);
        return false;
    }
    dispatch_sync(w->queue, ^{
        w->fresh = true;
        w->uses++;
    });
    if (g_server.start(s->ref)) {
        /* It never began, so no last call comes. */
        dispatch_async(w->queue, ^{
            s->stopped = s->ended = true;
            StreamOver(s);
        });
        return false;
    }
    w->stream = s;
    return true;
}

/* Takes the pictures in the colours the display shows now: each stream begins anew where they are others. On the
 * program's queue. */
static void TakeColours(void)
{
    struct colours now = DisplayColours();
    struct window *w;

    if (g_how && now.wide == g_colours.wide && now.bright == g_colours.bright) {
        return;
    }
    if (g_how) {
        CFRelease(g_how);
    }
    g_colours = now;
    g_how = StreamOptions(now);
    Log("vMac-M Windows: pictures in %s\n", now.bright ? "Display P3, past white" : now.wide ? "Display P3" : "sRGB");
    for (w = g_windows; w; w = w->next) {
        if (w->stream) {
            StopStream(w);
            StartStream(w); /* one that closed meanwhile gives no more pictures, and leaves with the agent's next list */
        }
    }
}

static void StopWindow(struct window *w)
{
    StopStream(w);
    dispatch_async(w->queue, ^{
        if (!w->ended) {
            Present(w->name, NULL, 0, 0, 0, 0, COLOURS_SRGB);
        }
        w->ended = w->gone = true;
        FreeUnused(w);
    });
}

static bool StartWindow(uint32_t wid, uint64_t name)
{
    struct window *w = __builtin_calloc(1, sizeof(*w));

    if (!w) {
        return false;
    }
    w->wid = wid;
    w->name = name;
    w->margin = -1;
    w->scale = 1;
    w->queue = dispatch_queue_create_with_target("com.vmac-m.windows.window", NULL, g_pictures);
    if (!StartStream(w)) {
        /* A window that closed meanwhile, or one macOS keeps to itself */
        w->ended = true;
        StopWindow(w);
        return false;
    }
    w->next = g_windows;
    g_windows = w;
    return true;
}

/*
 * While a window is captured, the window server draws macOS's pointer into the picture of macOS's whole screen, in
 * place of handing it to the display as a layer of its own (macOS 27.2.1). Windows draws the pointer over macOS's
 * windows itself, with macOS's look, so a window that Windows draws from that picture would show a second one behind
 * it. So macOS's pointer is hidden for as long as Windows shows windows by their own pictures: its look, which the
 * agent reads, changes all the same. The window server shows it again by itself where this program ends.
 */
static void HidePointer(bool hide)
{
    static bool hidden, asked;

    if (hide == hidden) {
        return;
    }
    if (!asked && g_server.property) {
        /* A program that is not in front may hide the pointer with this alone. */
        CFStringRef name = CFStringCreateWithCString(NULL, "SetsCursorInBackground", 0x08000100 /* UTF-8 */);
        asked = true;
        if (name) {
            g_server.property(g_server.connection(), g_server.connection(), name, kCFBooleanTrue);
            CFRelease(name);
        }
    }
    hidden = hide;
    if (hide) {
        CGDisplayHideCursor(CGMainDisplayID());
    } else {
        CGDisplayShowCursor(CGMainDisplayID());
    }
}

/* Takes pictures of the @n windows @wids, each under its name, and of no other. One with RESTS beside its number
 * keeps its last picture, and no more of it are taken until it is in a list without that. */
static void SetWindows(const uint64_t *wids, const uint64_t *names, size_t n)
{
    struct window **p, *w;
    uint64_t failed[64];
    size_t i, nfailed = 0;

    if (n) {
        HidePointer(true);
        TakeColours();
    }
    for (w = g_windows; w; w = w->next) {
        w->wanted = w->rests = false;
        for (i = 0; i < n; i++) {
            if (w->wid == (uint32_t)wids[i] && w->name == names[i]) {
                w->wanted = true;
                w->rests = wids[i] & RESTS;
            }
        }
    }
    for (p = &g_windows; (w = *p);) {
        if (!w->wanted || (!w->rests && !w->stream && !StartStream(w))) {
            /* Windows shows it no more, or it closed as it rested */
            *p = w->next;
            StopWindow(w);
            continue;
        }
        if (w->rests) {
            StopStream(w);
        }
        p = &w->next;
    }
    for (i = 0; i < n; i++) {
        bool there = false;
        for (w = g_windows; w; w = w->next) {
            there = there || w->name == names[i];
        }
        if (!there && !StartWindow((uint32_t)wids[i], names[i]) && nfailed < sizeof(failed) / sizeof(failed[0])) {
            failed[nfailed++] = names[i];
        }
    }
    if (nfailed) {
        Tell("failed", failed, nfailed);
    }
    if (!g_windows) {
        HidePointer(false);
    }
}

/* ------------------------------------------------------------------ the driver */

static bool OpenDriver(void)
{
    io_object_t service = IOServiceGetMatchingService(0, IOServiceMatching(DRIVER_CLASS));
    uint64_t features[3] = { 0, 0, 0 };
    uint32_t n = 3;

    if (!service) {
        return false;
    }
    if (IOServiceOpen(service, mach_task_self_, DRIVER_CLIENT, &g_driver)) {
        g_driver = 0;
    }
    IOObjectRelease(service);
    if (!g_driver) {
        return false;
    }
    if (IOConnectCallScalarMethod(g_driver, DRIVER_FEATURES, NULL, 0, features, &n) ||
        !(features[1] & DRIVER_HAS_WINDOWS)) {
        IOServiceClose(g_driver);
        g_driver = 0;
    }
    return g_driver != 0;
}

/* ------------------------------------------------------------------ the agent */

/* Tells the agent whether this program can take pictures, whether macOS lets it, and @what of the windows @names:
 * "failed" for those it got no picture of, "solid" for those opaque all over, "clear" for others. */
static void Tell(const char *what, const uint64_t *names, size_t n)
{
    xpc_object_t m, list;
    size_t i;

    if (!g_agent) {
        return;
    }
    m = xpc_dictionary_create(NULL, NULL, 0);
    xpc_dictionary_set_bool(m, "able", g_able);
    xpc_dictionary_set_bool(m, "allowed", g_allowed);
    if (what) {
        list = xpc_array_create(NULL, 0);
        for (i = 0; i < n; i++) {
            xpc_array_set_uint64(list, XPC_ARRAY_APPEND, names[i]);
        }
        xpc_dictionary_set_value(m, what, list);
        xpc_release(list);
    }
    xpc_connection_send_message(g_agent, m);
    xpc_release(m);
}

static void Handle(xpc_object_t m)
{
    xpc_object_t list = xpc_dictionary_get_value(m, "windows");
    size_t n = list ? xpc_array_get_count(list) / 2 : 0, i;

    if (xpc_dictionary_get_bool(m, "ask") && !g_allowed) {
        /* macOS asks the person, once, and lists this app in its settings. */
        CGRequestScreenCaptureAccess();
    }
    if (g_able && g_allowed && n <= 4096) {
        uint64_t *wids = __builtin_calloc(n + 1, sizeof(*wids));
        uint64_t *names = __builtin_calloc(n + 1, sizeof(*names));
        if (wids && names) {
            for (i = 0; i < n; i++) {
                wids[i] = xpc_array_get_uint64(list, 2 * i);
                names[i] = xpc_array_get_uint64(list, 2 * i + 1);
            }
            SetWindows(wids, names, n);
        }
        __builtin_free(wids);
        __builtin_free(names);
    }
    if (xpc_dictionary_get_bool(m, "tell")) {
        Tell(NULL, NULL, 0);
    }
}

/*
 * The agent went: no window is shown any more. The program ends, and launchd starts it anew at the agent's next
 * message. That is how a permission given meanwhile takes hold too: macOS looks at it as a program first talks to
 * the window server.
 */
static void AgentGone(void)
{
    g_agent = NULL;
    SetWindows(NULL, NULL, 0);
    dispatch_after(dispatch_time(DISPATCH_TIME_NOW, 2 * NSEC_PER_SEC), g_queue, ^{
        if (!g_agent) {
            exit(0);
        }
    });
}

static void Connected(xpc_connection_t c)
{
    if (xpc_connection_get_euid(c) != geteuid()) {
        xpc_connection_cancel(c);
        return;
    }
    if (g_agent) {
        /* An agent that started anew: its list is the one that counts. */
        xpc_connection_cancel(g_agent);
    }
    g_agent = xpc_retain(c);
    xpc_connection_set_event_handler(c, ^(xpc_object_t event) {
        if (xpc_get_type(event) == &_xpc_type_dictionary) {
            if (c == g_agent) {
                Handle(event);
            }
        } else if (c == g_agent) {
            AgentGone();
            xpc_release(c);
        }
    });
    xpc_connection_resume(c);
}

static void Prepare(void)
{
    g_queue = dispatch_queue_create("com.vmac-m.windows", NULL);
    g_kinds_queue = dispatch_queue_create("com.vmac-m.windows.kinds", NULL);
    g_pictures = dispatch_queue_create("com.vmac-m.windows.pictures", &_dispatch_queue_attr_concurrent);
    g_places = dispatch_semaphore_create(8);
    g_able = LookUpServer() && OpenDriver() && OpenMetal();
    g_allowed = CGPreflightScreenCaptureAccess();
    Log("vMac-M Windows: pictures of windows %s, the screen's recording %s\n",
        g_able ? "can be taken" : "cannot be taken here", g_allowed ? "allowed" : "not allowed");
}

/* Listens for the agent, on the program's queue. */
static void Listen(void)
{
    xpc_connection_t listener;

    listener = xpc_connection_create_mach_service("com.vmac-m.windows", g_queue, XPC_LISTENER);
    xpc_connection_set_event_handler(listener, ^(xpc_object_t event) {
        if (xpc_get_type(event) == &_xpc_type_connection) {
            Connected(event);
        } else {
            exit(1); /* started by hand, not by launchd */
        }
    });
    xpc_connection_resume(listener);
}

#ifdef VMAC_WINDOWS_TEST
/* A test program's way in: with @listen as the service the agent talks to, else through WindowsTestSet alone. */
bool WindowsTestStart(bool listen)
{
    Prepare();
    g_allowed = true;
    if (listen) {
        Listen();
    }
    return g_able;
}

void WindowsTestSet(const uint64_t *wids, const uint64_t *names, size_t n)
{
    dispatch_sync(g_queue, ^{ SetWindows(wids, names, n); });
}
#else
int main(void)
{
    Prepare();
    Listen();
    dispatch_main();
}
#endif
