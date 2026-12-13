// vMac-M by SvenGDK
// Copyright (C) 2026 SvenGDK
// SPDX-License-Identifier: GPL-2.0-or-later

/*
 * What the agent uses of macOS, declared here: the build has no Apple SDK. The classes are looked
 * up when the agent runs (objc_getClass), so only C functions and the Objective-C runtime are
 * linked, against the stubs in guest/stubs. Values of constants are those macOS defines.
 */
#ifndef VMAC_SDK_H
#define VMAC_SDK_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

/* ------------------------------------------------------------------ libSystem */

typedef long ssize_t;
typedef int pid_t;
typedef unsigned int uid_t;
typedef unsigned int gid_t;
typedef long off_t_; /* off_t is 64-bit on macOS */
typedef long time_t;
typedef unsigned short mode_t;
typedef unsigned int socklen_t;
typedef unsigned long tcflag_t;
typedef unsigned char cc_t;
typedef unsigned long speed_t;
typedef struct _opaque_pthread_t *pthread_t;
typedef struct { long sig; char opaque[56]; } pthread_mutex_t;
typedef struct { long sig; char opaque[40]; } pthread_cond_t;
typedef struct { long sig; char opaque[56]; } pthread_attr_t;

struct timespec { time_t tv_sec; long tv_nsec; };
struct pollfd { int fd; short events; short revents; };
struct termios {
    tcflag_t c_iflag, c_oflag, c_cflag, c_lflag;
    cc_t c_cc[20];
    speed_t c_ispeed, c_ospeed;
};
struct stat_ {
    int32_t st_dev; uint16_t st_mode; uint16_t st_nlink; uint64_t st_ino; uint32_t st_uid;
    uint32_t st_gid; int32_t st_rdev; struct timespec st_atimespec, st_mtimespec, st_ctimespec,
    st_birthtimespec; int64_t st_size; int64_t st_blocks; int32_t st_blksize; uint32_t st_flags;
    uint32_t st_gen; int32_t st_lspare; int64_t st_qspare[2];
};

#define O_RDONLY    0x0000
#define O_WRONLY    0x0001
#define O_RDWR      0x0002
#define O_NONBLOCK  0x0004
#define O_CREAT     0x0200
#define O_TRUNC     0x0400
#define O_EXCL      0x0800
#define O_EXLOCK    0x0020
#define O_NOCTTY    0x20000
#define O_CLOEXEC   0x1000000
#define F_GETFL     3
#define F_SETFL     4
#define POLLIN      0x0001
#define POLLOUT     0x0004
#define POLLERR     0x0008
#define POLLHUP     0x0010
#define POLLNVAL    0x0020
#define EINTR       4
#define EAGAIN      35
#define EBUSY       16
#define ENOENT      2
#define EPERM       1
#define EACCES      13
#define EEXIST      17
#define TCSANOW     0
#define TCIOFLUSH   3
#define SIGPIPE     13
#define SIG_IGN     ((void (*)(int))1)
#define S_IFMT      0170000
#define S_IFDIR     0040000
#define S_IFREG     0100000

extern int *__error(void);
#define errno (*__error())

int open(const char *path, int flags, ...);
int close(int fd);
ssize_t read(int fd, void *buf, size_t n);
ssize_t write(int fd, const void *buf, size_t n);
int fcntl(int fd, int cmd, ...);
int poll(struct pollfd *fds, unsigned int n, int timeout);
int tcgetattr(int fd, struct termios *t);
int tcsetattr(int fd, int when, const struct termios *t);
int tcflush(int fd, int what);
void cfmakeraw(struct termios *t);
int mkdir(const char *path, mode_t mode);
int unlink(const char *path);
int rmdir(const char *path);
int rename(const char *from, const char *to);
int stat(const char *path, struct stat_ *st) __asm("_stat");
int lstat(const char *path, struct stat_ *st) __asm("_lstat");
struct timeval { long tv_sec; int tv_usec; };
int futimes(int fd, const struct timeval *times);
int chmod(const char *path, mode_t mode);
ssize_t getxattr(const char *path, const char *name, void *value, size_t size, uint32_t position, int options);
ssize_t listxattr(const char *path, char *names, size_t size, int options);
int setxattr(const char *path, const char *name, const void *value, size_t size, uint32_t position, int options);
int usleep(unsigned int usec);
int nanosleep(const struct timespec *req, struct timespec *rem);
uid_t getuid(void);
pid_t getpid(void);
char *getenv(const char *name);
typedef void *posix_spawn_file_actions_t;
typedef void *posix_spawnattr_t;
int posix_spawn(pid_t *pid, const char *path, const posix_spawn_file_actions_t *actions,
                const posix_spawnattr_t *attrs, char *const argv[], char *const envp[]);
pid_t waitpid(pid_t pid, int *status, int options);
#define WNOHANG 1
int kill(pid_t pid, int sig);
#define SIGTERM 15
char ***_NSGetEnviron(void);
void *malloc(size_t n);
void *calloc(size_t n, size_t size);
void *realloc(void *p, size_t n);
void free(void *p);
void *memcpy(void *d, const void *s, size_t n);
void *memmove(void *d, const void *s, size_t n);
void *memset(void *d, int c, size_t n);
int memcmp(const void *a, const void *b, size_t n);
size_t strlen(const char *s);
int strcmp(const char *a, const char *b);
int strncmp(const char *a, const char *b, size_t n);
char *strchr(const char *s, int c);
char *strrchr(const char *s, int c);
char *strdup(const char *s);
int snprintf(char *buf, size_t n, const char *fmt, ...);
void exit(int code);
void (*signal(int sig, void (*handler)(int)))(int);
time_t time(time_t *t);
int pthread_create(pthread_t *t, const pthread_attr_t *a, void *(*f)(void *), void *arg);
int pthread_detach(pthread_t t);
int pthread_mutex_init(pthread_mutex_t *m, const void *attr);
int pthread_mutex_lock(pthread_mutex_t *m);
int pthread_mutex_unlock(pthread_mutex_t *m);
uint64_t mach_absolute_time(void);
#define RTLD_NOW 0x2
void *dlopen(const char *path, int mode);
void *dlsym(void *handle, const char *symbol);
#define RTLD_DEFAULT ((void *)-2)
int sysctlbyname(const char *name, void *oldp, size_t *oldlenp, void *newp, size_t newlen);
long strtol(const char *s, char **end, int base);
typedef struct { uint32_t numer; uint32_t denom; } mach_timebase_info_data_t;
int mach_timebase_info(mach_timebase_info_data_t *info);

/* CommonCrypto, in libSystem */
#define CC_SHA256_DIGEST_LENGTH 32
unsigned char *CC_SHA256(const void *data, uint32_t len, unsigned char *md);

/* ------------------------------------------------------------ CoreFoundation */

typedef const void *CFTypeRef;
typedef const struct __CFString *CFStringRef;
typedef const struct __CFArray *CFArrayRef;
typedef const struct __CFDictionary *CFDictionaryRef;
typedef const struct __CFNumber *CFNumberRef;
typedef const struct __CFBoolean *CFBooleanRef;
typedef const struct __CFAllocator *CFAllocatorRef;
typedef long CFIndex;
typedef unsigned long CFTypeID;
typedef uint32_t CFStringEncoding;
typedef bool Boolean;

#define kCFStringEncodingUTF8 0x08000100
#define kCFNumberSInt32Type   3
#define kCFNumberSInt64Type   4
#define kCFNumberDoubleType   13
#define CFSTR(s) ((CFStringRef)__builtin___CFStringMakeConstantString(s))

CFIndex CFArrayGetCount(CFArrayRef a);
const void *CFArrayGetValueAtIndex(CFArrayRef a, CFIndex i);
const void *CFDictionaryGetValue(CFDictionaryRef d, const void *key);
Boolean CFNumberGetValue(CFNumberRef n, int type, void *out);
Boolean CFBooleanGetValue(CFBooleanRef b);
Boolean CFStringGetCString(CFStringRef s, char *buf, CFIndex size, CFStringEncoding e);
CFIndex CFStringGetLength(CFStringRef s);
CFIndex CFStringGetMaximumSizeForEncoding(CFIndex length, CFStringEncoding e);
CFTypeID CFGetTypeID(CFTypeRef t);
CFTypeID CFStringGetTypeID(void);
CFTypeID CFNumberGetTypeID(void);
CFTypeID CFBooleanGetTypeID(void);
CFTypeID CFArrayGetTypeID(void);
CFTypeRef CFRetain(CFTypeRef t);
void CFRelease(CFTypeRef t);
extern const CFBooleanRef kCFBooleanTrue;
extern const CFBooleanRef kCFBooleanFalse;

typedef double CFTimeInterval;
#define kCFRunLoopRunFinished 1
extern const CFStringRef kCFRunLoopDefaultMode;
int32_t CFRunLoopRunInMode(CFStringRef mode, CFTimeInterval seconds, Boolean returnAfterSourceHandled);

extern const CFStringRef kCFPreferencesAnyApplication;
CFTypeRef CFPreferencesCopyAppValue(CFStringRef key, CFStringRef app);
void CFPreferencesSetAppValue(CFStringRef key, CFTypeRef value, CFStringRef app);
Boolean CFPreferencesAppSynchronize(CFStringRef app);

/* ---------------------------------------------------------------- CoreGraphics */

typedef double CGFloat;
typedef struct CGPoint { CGFloat x, y; } CGPoint;
typedef struct CGSize { CGFloat width, height; } CGSize;
typedef struct CGRect { CGPoint origin; CGSize size; } CGRect;
typedef uint32_t CGDirectDisplayID;
typedef uint32_t CGWindowID;
typedef struct CGImage *CGImageRef;
typedef struct CGDisplayMode *CGDisplayModeRef;

#define kCGWindowListOptionOnScreenOnly        (1 << 0)
#define kCGWindowListExcludeDesktopElements    (1 << 4)
#define kCGNullWindowID                        0

CFArrayRef CGWindowListCopyWindowInfo(uint32_t option, CGWindowID relativeTo);
bool CGRectMakeWithDictionaryRepresentation(CFDictionaryRef d, CGRect *rect);
CGDirectDisplayID CGMainDisplayID(void);
CGRect CGDisplayBounds(CGDirectDisplayID d);
CGDisplayModeRef CGDisplayCopyDisplayMode(CGDirectDisplayID d);
size_t CGDisplayModeGetPixelWidth(CGDisplayModeRef m);
size_t CGDisplayModeGetPixelHeight(CGDisplayModeRef m);
void CGDisplayModeRelease(CGDisplayModeRef m);
CFDictionaryRef CGSessionCopyCurrentDictionary(void);
/* Seconds since the session's last event of a kind: state 0 is the session's own and the hardware's
 * together (kCGEventSourceStateCombinedSessionState), kind ~0 any input (kCGAnyInputEventType). */
double CGEventSourceSecondsSinceLastEventType(int32_t state, uint32_t kind);
/* Whether a mouse button is down, by every source of input (state 0); button 0 is the left one. */
bool CGEventSourceButtonState(int32_t state, uint32_t button);
/* Mouse events of the agent's own, as a person's: kinds 1 down, 2 up, 5 moved, 6 dragged with the
 * left button; tap 0 is where a person's own events enter (kCGHIDEventTap). */
typedef struct __CGEvent *CGEventRef;
CGEventRef CGEventCreateMouseEvent(void *source, uint32_t kind, CGPoint position, uint32_t button);
void CGEventPost(uint32_t tap, CGEventRef event);
#define kCGEventLeftMouseDown 1
#define kCGEventLeftMouseUp 2
#define kCGEventMouseMoved 5
#define kCGEventLeftMouseDragged 6
bool CGPreflightScreenCaptureAccess(void);
bool CGRequestScreenCaptureAccess(void);
size_t CGImageGetWidth(CGImageRef i);
size_t CGImageGetHeight(CGImageRef i);

/* ------------------------------------------------------------------ Accessibility */

typedef const struct __AXUIElement *AXUIElementRef;
typedef const struct __AXValue *AXValueRef;
typedef int32_t AXError;
#define kAXErrorSuccess 0
#define kAXValueCGPointType 1
#define kAXValueCGSizeType 2

AXUIElementRef AXUIElementCreateApplication(pid_t pid);
AXError AXUIElementCopyElementAtPosition(AXUIElementRef application, float x, float y, AXUIElementRef *element);
AXError AXUIElementCopyAttributeValue(AXUIElementRef e, CFStringRef attr, CFTypeRef *value);
AXError AXUIElementSetAttributeValue(AXUIElementRef e, CFStringRef attr, CFTypeRef value);
AXError AXUIElementPerformAction(AXUIElementRef e, CFStringRef action);
AXError AXUIElementCopyActionNames(AXUIElementRef e, CFArrayRef *names);
AXError AXUIElementSetMessagingTimeout(AXUIElementRef e, float seconds);
AXValueRef AXValueCreate(int type, const void *value);
bool AXValueGetValue(AXValueRef v, int type, void *out);
bool AXIsProcessTrusted(void);
bool AXIsProcessTrustedWithOptions(CFDictionaryRef options);

/* ------------------------------------------------------------- Objective-C */

typedef bool BOOL;
#define YES true
#define NO false
#define nil ((id)0)
typedef long NSInteger;
typedef unsigned long NSUInteger;
typedef CGPoint NSPoint;
typedef CGSize NSSize;
typedef CGRect NSRect;
typedef struct { NSUInteger location, length; } NSRange;
#define NSNotFound ((NSUInteger)0x7fffffffffffffffL)

id objc_getClass(const char *name);
/* A class of the agent's own, made as it runs: the view a drag of its starts in. */
typedef void (*IMP)(void);
Class objc_allocateClassPair(Class superclass, const char *name, size_t extra);
void objc_registerClassPair(Class cls);
BOOL class_addMethod(Class cls, SEL name, IMP imp, const char *types);
SEL sel_registerName(const char *name);

#define NSUTF8StringEncoding 4
#define NSBitmapImageFileTypePNG 4
#define NSApplicationActivateAllWindows (1 << 0)
#define NSApplicationActivateIgnoringOtherApps (1 << 1)
#define NSActivityUserInitiatedAllowingIdleSystemSleep (0x00FFFFFFULL & ~(1ULL << 20))
#define NSActivityLatencyCritical 0xFF00000000ULL
#define NSJSONWritingSortedKeys (1 << 1)

/* Every message the agent sends, so the compiler knows its types. */
@protocol VMacMethods
+ (id)alloc;
- (id)init;
+ (id)stringWithUTF8String:(const char *)s;
- (id)initWithBytes:(const void *)bytes length:(NSUInteger)length encoding:(NSUInteger)encoding;
- (const char *)UTF8String;
- (NSUInteger)lengthOfBytesUsingEncoding:(NSUInteger)encoding;
- (BOOL)isEqualToString:(id)other;
+ (id)dataWithBytes:(const void *)bytes length:(NSUInteger)length;
+ (id)dataWithContentsOfFile:(id)path;
- (const void *)bytes;
- (NSUInteger)length;
- (BOOL)writeToFile:(id)path atomically:(BOOL)atomically;
+ (id)array;
+ (id)arrayWithObject:(id)object;
- (NSUInteger)count;
- (id)objectAtIndex:(NSUInteger)index;
- (void)addObject:(id)object;
+ (id)dictionary;
- (id)objectForKey:(id)key;
- (void)setObject:(id)object forKey:(id)key;
+ (id)numberWithBool:(BOOL)value;
+ (id)numberWithLongLong:(long long)value;
+ (id)numberWithDouble:(double)value;
- (long long)longLongValue;
- (double)doubleValue;
- (BOOL)boolValue;
+ (id)fileURLWithPath:(id)path;
+ (id)URLWithString:(id)string;
- (id)path;
- (BOOL)isFileURL;
- (id)lastPathComponent;
+ (id)generalPasteboard;
- (NSInteger)changeCount;
- (NSInteger)clearContents;
- (id)types;
- (id)pasteboardItems;
- (id)componentsJoinedByString:(id)separator;
- (BOOL)isEqual:(id)other;
- (BOOL)isKindOfClass:(Class)aClass;
- (id)dataForType:(id)type;
- (id)stringForType:(id)type;
- (BOOL)setData:(id)data forType:(id)type;
- (BOOL)setString:(id)string forType:(id)type;
- (BOOL)writeObjects:(id)objects;
- (id)readObjectsForClasses:(id)classes options:(id)options;
- (id)accessBehavior;
+ (id)sharedWorkspace;
- (id)frontmostApplication;
- (BOOL)openURL:(id)url;
+ (id)runningApplicationWithProcessIdentifier:(pid_t)pid;
+ (id)runningApplicationsWithBundleIdentifier:(id)bundle;
- (BOOL)hasPrefix:(id)prefix;
- (id)stringByAppendingString:(id)other;
- (id)substringFromIndex:(NSUInteger)index;
- (id)substringToIndex:(NSUInteger)index;
- (NSRange)rangeOfString:(id)part;
- (BOOL)launchApplication:(id)name;
- (id)fullPathForApplication:(id)name;
- (id)iconForFile:(id)path;
+ (id)sharedApplication;
- (BOOL)setActivationPolicy:(NSInteger)policy;
- (id)nextEventMatchingMask:(unsigned long long)mask untilDate:(id)date inMode:(id)mode dequeue:(BOOL)dequeue;
- (void)sendEvent:(id)event;
+ (id)dateWithTimeIntervalSinceNow:(double)seconds;
- (id)initWithContentRect:(NSRect)rect styleMask:(NSUInteger)style backing:(NSUInteger)backing defer:(BOOL)defer;
- (void)setLevel:(NSInteger)level;
- (void)setOpaque:(BOOL)opaque;
- (void)setBackgroundColor:(id)color;
+ (id)colorWithWhite:(double)white alpha:(double)alpha;
- (void)setIgnoresMouseEvents:(BOOL)ignores;
- (void)setHasShadow:(BOOL)shadow;
- (void)setReleasedWhenClosed:(BOOL)released;
- (void)setContentView:(id)view;
- (void)orderFrontRegardless;
- (void)orderOut:(id)sender;
- (void)setFrame:(NSRect)frame display:(BOOL)display;
- (id)initWithFrame:(NSRect)frame;
- (id)initWithPasteboardWriter:(id)writer;
- (void)setDraggingFrame:(NSRect)frame contents:(id)contents;
- (id)beginDraggingSessionWithItems:(id)items event:(id)event source:(id)source;
+ (id)pasteboardWithName:(id)name;
- (BOOL)fileExistsAtPath:(id)path isDirectory:(BOOL *)directory;
- (id)attributesOfItemAtPath:(id)path error:(id *)error;
- (id)bundleIdentifier;
- (id)localizedName;
- (id)icon;
- (pid_t)processIdentifier;
- (BOOL)activateWithOptions:(NSUInteger)options;
- (BOOL)terminate;
- (BOOL)isHidden;
- (BOOL)unhide;
- (CGImageRef)CGImageForProposedRect:(NSRect *)rect context:(id)context hints:(id)hints;
- (id)TIFFRepresentation;
- (id)initWithData:(id)data;
- (id)initWithCGImage:(CGImageRef)image;
- (id)representationUsingType:(NSUInteger)type properties:(id)properties;
+ (id)imageRepWithData:(id)data;
+ (id)currentSystemCursor;
- (id)image;
- (NSPoint)hotSpot;
- (NSSize)size;
+ (id)processInfo;
- (id)beginActivityWithOptions:(unsigned long long)options reason:(id)reason;
+ (id)JSONObjectWithData:(id)data options:(NSUInteger)options error:(id *)error;
+ (id)dataWithJSONObject:(id)object options:(NSUInteger)options error:(id *)error;
+ (id)defaultManager;
- (BOOL)createDirectoryAtPath:(id)path withIntermediateDirectories:(BOOL)intermediate
                   attributes:(id)attributes error:(id *)error;
- (BOOL)removeItemAtPath:(id)path error:(id *)error;
- (id)contentsOfDirectoryAtPath:(id)path error:(id *)error;
- (id)enumeratorAtPath:(id)path;
- (id)nextObject;
- (id)fileAttributes;
- (double)timeIntervalSince1970;
- (id)lowercaseString;
- (BOOL)containsObject:(id)object;
- (BOOL)hasSuffix:(id)suffix;
- (NSInteger)code;
- (id)stringByAppendingPathComponent:(id)component;
- (void)removeObjectForKey:(id)key;
- (void)removeObjectAtIndex:(NSUInteger)index;
- (id)allKeys;
- (NSUInteger)hash;
@end

/* ------------------------------------------------------------------- XPC, as the agent talks to vMac-M Windows */

typedef void *xpc_ref; /* an XPC object, which ARC leaves alone: let go of with xpc_release */
typedef void *dispatch_queue_ref;

extern struct { char opaque; } _xpc_type_dictionary;
dispatch_queue_ref dispatch_queue_create(const char *label, void *attr);
xpc_ref xpc_connection_create_mach_service(const char *name, dispatch_queue_ref q, uint64_t flags);
void xpc_connection_set_event_handler(xpc_ref c, void (^handler)(xpc_ref event));
void xpc_connection_resume(xpc_ref c);
void xpc_connection_cancel(xpc_ref c);
void xpc_connection_send_message(xpc_ref c, xpc_ref m);
const void *xpc_get_type(xpc_ref o);
void xpc_release(xpc_ref o);
xpc_ref xpc_dictionary_create(const char *const *keys, const xpc_ref *values, size_t n);
void xpc_dictionary_set_bool(xpc_ref d, const char *key, bool v);
void xpc_dictionary_set_value(xpc_ref d, const char *key, xpc_ref v);
bool xpc_dictionary_get_bool(xpc_ref d, const char *key);
xpc_ref xpc_dictionary_get_value(xpc_ref d, const char *key);
xpc_ref xpc_array_create(const xpc_ref *values, size_t n);
void xpc_array_set_uint64(xpc_ref a, size_t i, uint64_t v);
uint64_t xpc_array_get_uint64(xpc_ref a, size_t i);
size_t xpc_array_get_count(xpc_ref a);
#define XPC_ARRAY_APPEND ((size_t)-1)

#endif
