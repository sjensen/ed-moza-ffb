// EdMoza.Tap - weapon event sensor for Elite Dangerous (x64).
//
// Loaded as dinput8.dll from the game's exe directory. Forwards DirectInput8Create to the system
// DLL, then hooks four Wwise entry points so the bridge can see weapon fire and where it came from:
//
//   PostEvent             - one-shot weapon events (shots, dry clicks)
//   ExecuteActionOnEvent  - how continuous weapons stop (beams); without it a beam opens and never closes
//   SetPosition           - per-object transform, used for distance and azimuth
//   SetDefaultListeners   - which game object is the listener (the player)
//
// Honest scope: this patches code prologues in the process (MinHook), reads arguments, and writes to
// %LOCALAPPDATA%\EDMozaTap\. It writes no game data, no input state, no network traffic, and it
// never unhooks (unhooking at exit crashes games).

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include <math.h>
#include "MinHook.h"

#define RING_MAGIC 0x454D5450u /* "EMTP" */
#define RING_VERSION 2
#define RING_CAPACITY 256
#define OBJ_SLOTS 512

#pragma pack(push, 8)
typedef struct {
    uint32_t magic;
    uint16_t version;
    uint16_t header_bytes;
    uint16_t slot_bytes;
    uint16_t capacity;
    uint32_t game_pid;
    uint64_t session_id;
    uint64_t write_index;
    uint64_t heartbeat_ms;
    uint16_t overflow_policy;
    uint16_t flags;
    uint8_t  reserved[16];
} TapHeader; /* 64 bytes */

typedef struct {
    volatile uint64_t seq_version;
    uint64_t seq;
    uint64_t tick_ms;
    uint64_t unix_ms;
    uint64_t game_object;
    uint32_t event_id;
    uint16_t kind;        /* 1 = post, 2 = action */
    uint16_t semantic_id; /* action type for kind 2 */
    uint32_t flags;       /* bit0 positioned, bit1 no listener, bit2 far (>200 m) */
    float distance_m;
    float azimuth;
    uint32_t reserved;
} TapSlot; /* 64 bytes */
#pragma pack(pop)

typedef struct { TapHeader header; TapSlot slots[RING_CAPACITY]; } TapRing;

typedef unsigned int (*PostEventFn)(uint32_t, uint64_t, uint32_t, void*, void*, uint32_t, void*, uint32_t);
typedef unsigned int (*ExecActionFn)(uint32_t, uint32_t, uint64_t, int32_t, uint32_t, uint32_t);
typedef unsigned int (*SetPositionFn)(uint64_t, const float*);
typedef unsigned int (*SetDefaultListenersFn)(const uint64_t*, uint32_t);
/* The NAME-based overloads are separate exported symbols. Frontier's newer ships (the Nomad is
 * 2026-era) can post weapon audio through these, and the ID-based detour never sees them: the gun is
 * audible in game and completely invisible to the tap, which reads as "no haptics at all". */
typedef unsigned int (*PostEventNameFn)(const char*, uint64_t, uint32_t, void*, void*, uint32_t, void*, uint32_t);
typedef unsigned int (*ExecActionNameFn)(const char*, uint32_t, uint64_t, int32_t, uint32_t, uint32_t);

typedef struct {
    uint64_t id;
    float px, py, pz;
    float fx, fy, fz;
    float ux, uy, uz;
    uint32_t valid;
} ObjState;

static TapRing*      g_ring = NULL;
static HANDLE        g_map  = NULL;
static FILE*         g_log  = NULL;
static PostEventFn   g_origPost = NULL;
static ExecActionFn  g_origAct  = NULL;
static SetPositionFn g_origPos  = NULL;
static SetDefaultListenersFn g_origDefListeners = NULL;
static PostEventNameFn g_origPostName = NULL;
static ExecActionNameFn g_origActName = NULL;
static volatile LONG g_namePosts = 0;
static volatile uint64_t g_seq = 0;
static char          g_path[MAX_PATH];
static CRITICAL_SECTION g_lock;

static ObjState g_objs[OBJ_SLOTS];
static volatile uint64_t g_listenerId = 0;
static ObjState g_listener;
static volatile LONG g_posCalls = 0;

static void LogLine(const char* fmt, ...)
{
    if (!g_log) return;
    EnterCriticalSection(&g_lock);
    va_list ap; va_start(ap, fmt);
    vfprintf(g_log, fmt, ap);
    va_end(ap);
    fputc('\n', g_log);
    fflush(g_log);
    LeaveCriticalSection(&g_lock);
}

static uint64_t NowUnixMs(void)
{
    FILETIME ft; GetSystemTimeAsFileTime(&ft);
    ULARGE_INTEGER u; u.LowPart = ft.dwLowDateTime; u.HighPart = ft.dwHighDateTime;
    return (u.QuadPart - 116444736000000000ULL) / 10000ULL;
}

static ObjState* ObjSlot(uint64_t id, int create)
{
    if (!id) return NULL;
    unsigned h = (unsigned)((id * 2654435761u) >> 8) & (OBJ_SLOTS - 1);
    for (unsigned i = 0; i < 8; ++i) {
        ObjState* s = &g_objs[(h + i) & (OBJ_SLOTS - 1)];
        if (s->id == id) return s;
        if (s->id == 0 && create) { s->id = id; s->valid = 0; return s; }
    }
    return NULL;
}

static void Publish(uint32_t kind, uint32_t eventId, uint64_t gameObject, uint16_t semantic)
{
    if (!g_ring) return;

    /* Distance and azimuth from the object to the listener, when both transforms are known. */
    float dist = -1.0f, az = 0.0f;
    uint32_t flags = 0;
    ObjState* o = ObjSlot(gameObject, 0);
    if (!g_listener.valid) flags |= 2u;
    if (o && o->valid && g_listener.valid) {
        float dx = o->px - g_listener.px, dy = o->py - g_listener.py, dz = o->pz - g_listener.pz;
        dist = sqrtf(dx * dx + dy * dy + dz * dz);
        /* Wwise is left-handed; right = up x front. Convention taken from the NHOE study and NOT yet
           verified against in-game geometry - treat azimuth as unproven until a known-offset test. */
        float rx = g_listener.uy * g_listener.fz - g_listener.uz * g_listener.fy;
        float ry = g_listener.uz * g_listener.fx - g_listener.ux * g_listener.fz;
        float rz = g_listener.ux * g_listener.fy - g_listener.uy * g_listener.fx;
        float fwd = dx * g_listener.fx + dy * g_listener.fy + dz * g_listener.fz;
        float rgt = dx * rx + dy * ry + dz * rz;
        az = atan2f(rgt, fwd) * 57.2957795f;
        flags |= 1u;
        if (dist > 200.0f) flags |= 4u;
    }

    const uint64_t next = ++g_seq;
    TapSlot* slot = &g_ring->slots[(next - 1) & (RING_CAPACITY - 1)];
    const uint64_t prev = slot->seq_version;
    const uint64_t writing = (prev & ~1ULL) + 1ULL;
    slot->seq_version = writing;
    MemoryBarrier();
    slot->seq = next;
    slot->tick_ms = GetTickCount64();
    slot->unix_ms = NowUnixMs();
    slot->game_object = gameObject;
    slot->event_id = eventId;
    slot->kind = (uint16_t)kind;
    slot->semantic_id = semantic;
    slot->flags = flags;
    slot->distance_m = dist;
    slot->azimuth = az;
    slot->reserved = 0;
    MemoryBarrier();
    slot->seq_version = writing + 1ULL;
    g_ring->header.write_index = next;
    g_ring->header.heartbeat_ms = NowUnixMs();

    /* Mirror cap. 40 000 was hit mid-sortie in a live 2-hour session and the tap went silent with the
     * game still running - the weapons runtime then sees nothing at all, which reads as "no haptics".
     * Sized for a full evening (250 000 events ~ 45 MB); the ring keeps its own bound. */
    if (g_seq <= 250000)
        LogLine("ev seq=%llu tick=%llu id=%u obj=%llu kind=%u sem=%u d=%.1f az=%.1f fl=%u",
                (unsigned long long)next, (unsigned long long)slot->tick_ms, eventId,
                (unsigned long long)gameObject, (unsigned)kind, (unsigned)semantic,
                dist, az, flags);
}

static unsigned int __cdecl DetourPostEvent(uint32_t eventId, uint64_t gameObjectId, uint32_t flags,
                                             void* cb, void* cookie, uint32_t extSrc, void* extInfo,
                                             uint32_t playingId)
{
    unsigned int r = g_origPost ? g_origPost(eventId, gameObjectId, flags, cb, cookie, extSrc,
                                             extInfo, playingId) : 0;
    Publish(1, eventId, gameObjectId, 0);
    return r;
}

static unsigned int __cdecl DetourExecuteAction(uint32_t eventId, uint32_t actionType,
                                                 uint64_t gameObjectId, int32_t transition,
                                                 uint32_t curve, uint32_t playingId)
{
    unsigned int r = g_origAct ? g_origAct(eventId, actionType, gameObjectId, transition, curve,
                                           playingId) : 0;
    Publish(2, eventId, gameObjectId, (uint16_t)actionType);
    return r;
}

/* FNV-1a: a name-based event has no numeric id, so publish a stable 32-bit hash of the name and log
 * the name next to the hash. The cue map can then key on the hash like any other id. */
static uint32_t NameHash(const char* s)
{
    uint32_t h = 2166136261u;
    if (!s) return 0;
    while (*s) { h ^= (uint8_t)*s++; h *= 16777619u; }
    return h;
}

static void PublishNamed(uint32_t kind, const char* name, uint64_t gameObject, uint16_t semantic)
{
    const uint32_t id = NameHash(name);
    InterlockedIncrement(&g_namePosts);
    Publish(kind, id, gameObject, semantic);
    LogLine("named kind=%u id=%u obj=%llu name=%s", (unsigned)kind, id,
            (unsigned long long)gameObject, name ? name : "(null)");
}

static unsigned int __cdecl DetourPostEventName(const char* name, uint64_t gameObjectId, uint32_t flags,
                                                 void* cb, void* cookie, uint32_t extSrc,
                                                 void* extInfo, uint32_t playingId)
{
    unsigned int r = g_origPostName ? g_origPostName(name, gameObjectId, flags, cb, cookie, extSrc,
                                                     extInfo, playingId) : 0;
    PublishNamed(1, name, gameObjectId, 0);
    return r;
}

static unsigned int __cdecl DetourExecuteActionName(const char* name, uint32_t actionType,
                                                     uint64_t gameObjectId, int32_t transition,
                                                     uint32_t curve, uint32_t playingId)
{
    unsigned int r = g_origActName ? g_origActName(name, actionType, gameObjectId, transition, curve,
                                                   playingId) : 0;
    PublishNamed(2, name, gameObjectId, (uint16_t)actionType);
    return r;
}

static unsigned int __cdecl DetourSetPosition(uint64_t gameObjectId, const float* transform)
{
    unsigned int r = g_origPos ? g_origPos(gameObjectId, transform) : 0;
    if (!transform) return r;
    InterlockedIncrement(&g_posCalls);
    ObjState* s = ObjSlot(gameObjectId, 1);
    if (!s) return r;
    s->px = transform[0]; s->py = transform[1]; s->pz = transform[2];
    s->fx = transform[3]; s->fy = transform[4]; s->fz = transform[5];
    s->ux = transform[6]; s->uy = transform[7]; s->uz = transform[8];
    s->valid = 1;
    if (gameObjectId == g_listenerId) g_listener = *s;
    return r;
}

static unsigned int __cdecl DetourSetDefaultListeners(const uint64_t* ids, uint32_t count)
{
    unsigned int r = g_origDefListeners ? g_origDefListeners(ids, count) : 0;
    if (count && ids) g_listenerId = ids[0];
    return r;
}

static void BuildLogPath(void)
{
    char base[MAX_PATH] = {0};
    DWORD n = GetEnvironmentVariableA("LOCALAPPDATA", base, MAX_PATH);
    if (!n || n >= MAX_PATH) {
        GetModuleFileNameA(NULL, base, MAX_PATH);
        char* slash = strrchr(base, '\\');
        if (slash) *slash = 0;
    }
    snprintf(g_path, sizeof(g_path), "%s\\EDMozaTap", base);
    CreateDirectoryA(g_path, NULL);
    char logPath[MAX_PATH];
    snprintf(logPath, sizeof(logPath), "%s\\tap.log", g_path);
    g_log = fopen(logPath, "a");
}

static int OpenRing(void)
{
    char binPath[MAX_PATH];
    snprintf(binPath, sizeof(binPath), "%s\\tap.bin", g_path);
    const uint64_t size64 = (uint64_t)sizeof(TapRing);
    const SIZE_T size = (SIZE_T)size64;

    /* A file mapping is backed by a real file: open it, size it, then map the handle. Passing the
       path as the mapping NAME fails with ERROR_PATH_NOT_FOUND - that bug cost one test session. */
    HANDLE hFile = CreateFileA(binPath, GENERIC_READ | GENERIC_WRITE,
                               FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS,
                               FILE_ATTRIBUTE_NORMAL, NULL);
    if (hFile == INVALID_HANDLE_VALUE) {
        LogLine("edmoza-tap: CreateFile failed for %s (err=%lu)", binPath, (unsigned long)GetLastError());
        return 0;
    }
    LARGE_INTEGER sz; sz.QuadPart = (LONGLONG)size64;
    if (!SetFilePointerEx(hFile, sz, NULL, FILE_BEGIN) || !SetEndOfFile(hFile)) {
        LogLine("edmoza-tap: sizing ring file failed (err=%lu)", (unsigned long)GetLastError());
        CloseHandle(hFile);
        return 0;
    }
    g_map = CreateFileMappingA(hFile, NULL, PAGE_READWRITE, 0, 0, NULL);
    CloseHandle(hFile);
    if (!g_map) {
        LogLine("edmoza-tap: CreateFileMapping failed (err=%lu)", (unsigned long)GetLastError());
        return 0;
    }
    g_ring = (TapRing*)MapViewOfFile(g_map, FILE_MAP_ALL_ACCESS, 0, 0, size);
    if (!g_ring) return 0;

    ZeroMemory(g_ring, size);
    g_ring->header.magic = RING_MAGIC;
    g_ring->header.version = RING_VERSION;
    g_ring->header.header_bytes = (uint16_t)sizeof(TapHeader);
    g_ring->header.slot_bytes = (uint16_t)sizeof(TapSlot);
    g_ring->header.capacity = RING_CAPACITY;
    g_ring->header.game_pid = GetCurrentProcessId();
    g_ring->header.session_id = NowUnixMs() ^ ((uint64_t)GetCurrentProcessId() << 32);
    g_ring->header.heartbeat_ms = NowUnixMs();
    g_ring->header.overflow_policy = 1; /* drop newest */
    g_ring->header.flags = 1;           /* active */
    return 1;
}

static DWORD WINAPI HeartbeatThread(LPVOID p)
{
    (void)p;
    unsigned ticks = 0;
    for (;;) {
        if (g_ring) g_ring->header.heartbeat_ms = NowUnixMs();
        Sleep(500);
        /* Every ~30 s, prove which hooks are actually receiving calls. If a weapon is audible in game
           while these counters sit still, the game is calling something we do not hook. */
        if (++ticks % 60 == 0)
            LogLine("edmoza-tap: alive seq=%llu name_posts=%ld pos_calls=%ld",
                    (unsigned long long)g_seq, (long)g_namePosts, (long)g_posCalls);
    }
}

static int HookByName(HMODULE exe, const char* name, void* detour, void** original, const char* label)
{
    void* target = (void*)GetProcAddress(exe, name);
    if (!target) { LogLine("edmoza-tap: %s export NOT FOUND", label); return 0; }
    if (MH_CreateHook(target, detour, original) != MH_OK) {
        LogLine("edmoza-tap: MH_CreateHook failed for %s", label); return 0;
    }
    if (MH_EnableHook(target) != MH_OK) {
        LogLine("edmoza-tap: MH_EnableHook failed for %s", label); return 0;
    }
    LogLine("edmoza-tap: %s hooked at %p", label, target);
    return 1;
}

static DWORD WINAPI InitThread(LPVOID p)
{
    (void)p;
    InitializeCriticalSection(&g_lock);
    BuildLogPath();
    LogLine("edmoza-tap: loaded, pid=%lu", (unsigned long)GetCurrentProcessId());

    if (!OpenRing()) {
        LogLine("edmoza-tap: FATAL ring not created (err=%lu)", (unsigned long)GetLastError());
        return 1;
    }
    LogLine("edmoza-tap: ring=%s tap.bin session=%llu", g_path,
            (unsigned long long)g_ring->header.session_id);

    HMODULE exe = GetModuleHandleA(NULL);
    if (MH_Initialize() != MH_OK) {
        LogLine("edmoza-tap: MH_Initialize failed");
        return 1;
    }

    int ok = 0;
    ok += HookByName(exe,
        "?PostEvent@SoundEngine@AK@@YAKK_KKP6AXW4AkCallbackType@@PEAUAkCallbackInfo@@@Z"
        "PEAXKPEAUAkExternalSourceInfo@@K@Z",
        (void*)&DetourPostEvent, (void**)&g_origPost, "PostEvent");
    ok += HookByName(exe,
        "?ExecuteActionOnEvent@SoundEngine@AK@@YA?AW4AKRESULT@@KW4AkActionOnEventType@12@_KJ"
        "W4AkCurveInterpolation@@K@Z",
        (void*)&DetourExecuteAction, (void**)&g_origAct, "ExecuteActionOnEvent");
    ok += HookByName(exe,
        "?SetPosition@SoundEngine@AK@@YA?AW4AKRESULT@@_KAEBVAkTransform@@@Z",
        (void*)&DetourSetPosition, (void**)&g_origPos, "SetPosition");
    ok += HookByName(exe,
        "?SetDefaultListeners@SoundEngine@AK@@YA?AW4AKRESULT@@PEB_KK@Z",
        (void*)&DetourSetDefaultListeners, (void**)&g_origDefListeners, "SetDefaultListeners");

    /* Name-based overloads: same Wwise API, separate exports. Missing them is not fatal (older builds
       may not export them), but a gun that is audible in game and invisible in tap.log is exactly the
       signature of this gap. */
    int named = 0;
    named += HookByName(exe,
        "?PostEvent@SoundEngine@AK@@YAKPEBD_KKP6AXW4AkCallbackType@@PEAUAkCallbackInfo@@@Z"
        "PEAXKPEAUAkExternalSourceInfo@@K@Z",
        (void*)&DetourPostEventName, (void**)&g_origPostName, "PostEvent(name)");
    named += HookByName(exe,
        "?ExecuteActionOnEvent@SoundEngine@AK@@YA?AW4AKRESULT@@PEBDW4AkActionOnEventType@12@_KJ"
        "W4AkCurveInterpolation@@K@Z",
        (void*)&DetourExecuteActionName, (void**)&g_origActName, "ExecuteActionOnEvent(name)");

    LogLine("edmoza-tap: %d/4 hooks installed (+%d/2 name-based), publishing", ok, named);
    CreateThread(NULL, 0, HeartbeatThread, NULL, 0, NULL);
    return ok ? 0 : 1;
}

BOOL WINAPI DllMain(HINSTANCE inst, DWORD reason, LPVOID reserved)
{
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(inst);
        // Never install hooks here: DllMain runs under the loader lock.
        CreateThread(NULL, 0, InitThread, NULL, 0, NULL);
    }
    // DLL_PROCESS_DETACH: intentionally nothing. Unhooking here deadlocks.
    return TRUE;
}

/* ---- DirectInput8 proxy ------------------------------------------------------------- */

typedef HRESULT (WINAPI *DirectInput8CreateFn)(HINSTANCE, DWORD, const void*, void**, void*);

HRESULT WINAPI DirectInput8Create(HINSTANCE hinst, DWORD version, const void* riid,
                                  void** out, void* outer)
{
    static HMODULE sys = NULL;
    static DirectInput8CreateFn fn = NULL;
    if (!fn) {
        char path[MAX_PATH];
        GetSystemDirectoryA(path, MAX_PATH);
        strncat(path, "\\dinput8.dll", MAX_PATH - strlen(path) - 1);
        sys = LoadLibraryA(path);
        if (sys) fn = (DirectInput8CreateFn)GetProcAddress(sys, "DirectInput8Create");
    }
    if (!fn) return E_FAIL;
    return fn(hinst, version, riid, out, outer);
}
