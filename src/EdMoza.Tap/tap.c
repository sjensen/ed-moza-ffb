// EdMoza.Tap - weapon event sensor for Elite Dangerous (x64).
//
// Loaded as dinput8.dll from the game's exe directory. It forwards DirectInput8Create to the
// system DLL, then hooks the audio engine's PostEvent so the bridge can see weapon shots.
//
// Honest scope of what it does to the game:
//   * patches the prologue of AK::SoundEngine::PostEvent (code bytes in .text + page perms)
//   * writes no game data structures, no input state, no network traffic
//   * publishes events to %LOCALAPPDATA%\EDMozaTap\tap.bin for a reader to consume
//   * never unhooks; the DLL is not unloadable by design (unhooking in DllMain deadlocks)
//
// Resolution is by export name: this build of EliteDangerous64.exe exports
// ?PostEvent@SoundEngine@AK@@YAKK_KKP6AXW4AkCallbackType@@PEAUAkCallbackInfo@@@ZPEAXKPEAUAkExternalSourceInfo@@K@Z
// (verified with objdump -p against the installed exe, 2026-12-19). If resolution fails the
// tap stays inert and writes why.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <stdint.h>
#include <string.h>
#include "MinHook.h"

#define RING_MAGIC 0x454D5450u /* "EMTP" */
#define RING_VERSION 2
#define RING_CAPACITY 256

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
    uint16_t kind;
    uint16_t semantic_id;
    uint32_t flags;
    float distance_m;
    float azimuth;
    uint32_t reserved;
} TapSlot; /* 64 bytes */
#pragma pack(pop)

typedef struct { TapHeader header; TapSlot slots[RING_CAPACITY]; } TapRing;

typedef unsigned int (*PostEventFn)(uint32_t eventId, uint64_t gameObjectId, uint32_t flags,
                                    void* callback, void* cookie, uint32_t extSrcCookie,
                                    void* extSrcInfo, uint32_t playingId);

static TapRing*   g_ring      = NULL;
static HANDLE     g_map       = NULL;
static FILE*      g_log       = NULL;
static PostEventFn g_orig     = NULL;
static volatile uint64_t g_seq = 0;
static volatile LONG     g_installed = 0;
static char       g_path[MAX_PATH];
static CRITICAL_SECTION g_lock;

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

static void Publish(uint32_t eventId, uint64_t gameObject)
{
    if (!g_ring) return;
    const uint64_t next = ++g_seq;
    TapSlot* slot = &g_ring->slots[(next - 1) & (RING_CAPACITY - 1)];
    const uint64_t prev = slot->seq_version;
    const uint64_t writing = (prev & ~1ULL) + 1ULL;   /* odd = being written */
    slot->seq_version = writing;
    MemoryBarrier();
    slot->seq = next;
    slot->tick_ms = GetTickCount64();
    slot->unix_ms = NowUnixMs();
    slot->game_object = gameObject;
    slot->event_id = eventId;
    slot->kind = 1;             /* post */
    slot->semantic_id = 0;      /* classification happens in the bridge for now */
    slot->flags = 0;            /* attribution lands in W2 (spatial cache) */
    slot->distance_m = -1.0f;
    slot->azimuth = 0.0f;
    slot->reserved = 0;
    MemoryBarrier();
    slot->seq_version = writing + 1ULL;
    g_ring->header.write_index = next;
    g_ring->header.heartbeat_ms = NowUnixMs();
    /* Text mirror so a test session can be read without any tooling. Capped so a
       long session cannot fill the disk. */
    if (g_seq <= 20000)
        LogLine("ev seq=%llu tick=%llu id=%u obj=%llu",
                (unsigned long long)next, (unsigned long long)slot->tick_ms,
                eventId, (unsigned long long)gameObject);
}

static unsigned int __cdecl DetourPostEvent(uint32_t eventId, uint64_t gameObjectId,
                                            uint32_t flags, void* callback, void* cookie,
                                            uint32_t extSrcCookie, void* extSrcInfo,
                                            uint32_t playingId)
{
    unsigned int r = g_orig ? g_orig(eventId, gameObjectId, flags, callback, cookie,
                                     extSrcCookie, extSrcInfo, playingId) : 0;
    Publish(eventId, gameObjectId);
    return r;
}

static BOOL CALLBACK FindExeDir(HWND hwnd, LPARAM lp) { (void)hwnd; (void)lp; return TRUE; }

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
    const DWORD size = (DWORD)size64;

    /* A file mapping is backed by a real file: open it first, size it, then map the handle.
       Passing the path as the mapping NAME fails with ERROR_PATH_NOT_FOUND (name cannot
       contain backslashes) - that bug cost us one test session. */
    HANDLE hFile = CreateFileA(binPath, GENERIC_READ | GENERIC_WRITE,
                               FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS,
                               FILE_ATTRIBUTE_NORMAL, NULL);
    if (hFile == INVALID_HANDLE_VALUE) {
        LogLine("edmoza-tap: CreateFile failed for %s (err=%lu)", binPath, (unsigned long)GetLastError());
        return 0;
    }
    LARGE_INTEGER sz; sz.QuadPart = size64;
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
    for (;;) {
        if (g_ring) g_ring->header.heartbeat_ms = NowUnixMs();
        Sleep(500);
    }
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
    LogLine("edmoza-tap: ring=%s\tap.bin session=%llu", g_path,
            (unsigned long long)g_ring->header.session_id);

    HMODULE exe = GetModuleHandleA(NULL);
    const char* idName =
        "?PostEvent@SoundEngine@AK@@YAKK_KKP6AXW4AkCallbackType@@PEAUAkCallbackInfo@@@Z"
        "PEAXKPEAUAkExternalSourceInfo@@K@Z";
    void* target = (void*)GetProcAddress(exe, idName);
    if (!target) {
        LogLine("edmoza-tap: PostEvent export NOT FOUND - tap is inert");
        return 1;
    }
    LogLine("edmoza-tap: PostEvent at %p (module %p)", target, (void*)exe);

    if (MH_Initialize() != MH_OK) {
        LogLine("edmoza-tap: MH_Initialize failed");
        return 1;
    }
    if (MH_CreateHook(target, (LPVOID)&DetourPostEvent, (LPVOID*)&g_orig) != MH_OK) {
        LogLine("edmoza-tap: MH_CreateHook failed");
        return 1;
    }
    if (MH_EnableHook(target) != MH_OK) {
        LogLine("edmoza-tap: MH_EnableHook failed");
        return 1;
    }
    InterlockedExchange(&g_installed, 1);
    LogLine("edmoza-tap: hook installed, publishing");

    CreateThread(NULL, 0, HeartbeatThread, NULL, 0, NULL);
    return 0;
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
