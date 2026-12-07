/* libMOZA_SDK.so — headless stubs shim reproducing the MOZA C ABI (moza.h)
 * enough for the interop marshaling tests. It is NOT the real SDK: it fakes
 * the device side and *captures* the arguments the binding hands over so a
 * test can assert the marshaler produced the exact MOZA_VT_LIST bytes.
 *
 * Structs are #pragma pack(1) exactly as in moza.h. MOZA_VALUE is 16 bytes:
 *   type int32 @0, data union @4, size uint32 @12.
 */
#include <stdint.h>
#include <string.h>
#include <stdio.h>

#define MOZA_FALSE ((uint8_t)0)
#define MOZA_TRUE  ((uint8_t)1)

typedef enum {
    MOZA_ERR_UNKNOWN = -1,
    MOZA_ERR_NO_ERROR = 0,
    MOZA_ERR_SERVICE_NOT_FOUND,
    MOZA_ERR_SERVICE_VERSION_MISMATCH,
    MOZA_ERR_INVALID_ARGUMENT,
    MOZA_ERR_NOT_INITIALIZED,
    MOZA_ERR_ALREADY_INITIALIZED,
    MOZA_ERR_BUFFER_TOO_SMALL,
    MOZA_ERR_DEVICE_NOT_FOUND,
    MOZA_ERR_DEVICE_NOT_OPEN,
    MOZA_ERR_INVALID_HANDLE,
    MOZA_ERR_BUSY,
    MOZA_ERR_TIMEOUT,
    MOZA_ERR_NOT_SUPPORTED,
    MOZA_ERR_PARAMETER_READ_COMMAND_ERROR,
    MOZA_ERR_PARAMETER_WRITE_COMMAND_ERROR,
    MOZA_ERR_INDEX_OUT_OF_BOUNDS,
    MOZA_ERR_PENDING
} MOZA_ERRNO;

typedef enum { MOZA_VT_INVALID=0, MOZA_VT_NULL, MOZA_VT_INT, MOZA_VT_UINT,
               MOZA_VT_DOUBLE, MOZA_VT_BOOL, MOZA_VT_STRING, MOZA_VT_BINARY,
               MOZA_VT_LIST } MOZA_VALUE_TYPE;

#pragma pack(push, 1)
typedef struct MOZA_VALUE_ {
    MOZA_VALUE_TYPE type;
    union {
        int64_t  intValue;
        uint64_t uintValue;
        double   doubleValue;
        uint8_t  boolValue;
        struct { char*          data; uint32_t size; } stringValue;
        struct { uint8_t*       data; uint32_t size; } binaryValue;
        struct { struct MOZA_VALUE_* items; uint32_t size; } listValue;
    } data;
} MOZA_VALUE;

typedef struct MOZA_DEVICE_INFO_ {
    uint32_t id;
    char     name[64];
    char     portName[256];
    uint16_t vendorId;
    uint16_t productId;
    int      category;
    int      type;
    int      state;
    uint8_t  hidDeviceCount;
    void*    reserved;
} MOZA_DEVICE_INFO;

typedef struct MOZA_COMMAND_INFO_ {
    int32_t id;
    char    name[64];
    uint8_t requestArgumentsCount;
    uint8_t responseArgumentsCount;
    void*   reserved;
} MOZA_COMMAND_INFO;
#pragma pack(pop)

typedef struct MOZA_DEVICE_HANDLE_* MOZA_DEVICE_HANDLE;
typedef uint32_t MOZA_DEVICE_ID;
typedef uint32_t MOZA_SIZE;
typedef int32_t  MOZA_COMMAND_ID;
typedef int32_t  MOZA_PARAMETER_ID;

/* ---- capture state (read back through Shim_* helpers) ---- */
static int               shim_initialized = 0;
static int               shim_shutdown    = 0;
static int32_t           shim_last_command_id    = -1;
static char              shim_last_command_name[128] = {0};
static uint32_t          shim_last_arg_count = 0;
static MOZA_VALUE        shim_last_args[64];
static MOZA_PARAMETER_ID shim_last_param_id   = -1;

/* ============ Moza_* (what the binding calls) ============ */

MOZA_ERRNO Moza_Initialize(void) { shim_initialized = 1; return MOZA_ERR_NO_ERROR; }
void       Moza_Shutdown(void)   { shim_shutdown = 1; return; }

uint32_t   Moza_GetSdkVersionNumber(void) { return 0; }
const char* Moza_GetSdkVersionString(void) { return "0.0.0.stub"; }

MOZA_ERRNO Moza_DeviceGetList(MOZA_DEVICE_INFO* infos, MOZA_SIZE* infosSize) {
    if (infos == NULL) { *infosSize = 1; return MOZA_ERR_NO_ERROR; }
    if (*infosSize < 1) { *infosSize = 1; return MOZA_ERR_BUFFER_TOO_SMALL; }
    memset(infos, 0, sizeof(MOZA_DEVICE_INFO));
    infos[0].id = 7u;
    memcpy(infos[0].name, "Base Frame 1", 13);
    memcpy(infos[0].portName, "/dev/usb/1", 11);
    infos[0].vendorId = 0x1689;
    infos[0].productId = 0x0045;
    infos[0].category = 2;           /* MOZA_DC_AS */
    infos[0].type = 1 << 4;          /* MOZA_DT_AS_STICK */
    infos[0].state = 1;              /* MOZA_DS_NORMAL */
    infos[0].hidDeviceCount = 1;
    *infosSize = 1;
    return MOZA_ERR_NO_ERROR;
}

MOZA_ERRNO Moza_DeviceOpen(MOZA_DEVICE_ID deviceId, MOZA_DEVICE_HANDLE* handle) {
    (void)deviceId;
    *handle = (MOZA_DEVICE_HANDLE)0x1234;
    return MOZA_ERR_NO_ERROR;
}

MOZA_ERRNO Moza_DeviceClose(MOZA_DEVICE_HANDLE handle) {
    (void)handle;
    return MOZA_ERR_NO_ERROR;
}

MOZA_ERRNO Moza_DeviceCommandGetInfoByName(MOZA_DEVICE_HANDLE handle, const char* commandName,
                                           MOZA_COMMAND_INFO* info) {
    (void)handle;
    memset(info, 0, sizeof(MOZA_COMMAND_INFO));
    info->id = 700;                              /* vendor renumber demo */
    strncpy(info->name, commandName, sizeof(info->name) - 1);
    strncpy(shim_last_command_name, commandName, sizeof(shim_last_command_name) - 1);
    return MOZA_ERR_NO_ERROR;
}

MOZA_ERRNO Moza_DeviceCommandSendSync(MOZA_DEVICE_HANDLE handle, MOZA_COMMAND_ID commandId,
                                      const MOZA_VALUE* arguments, int32_t timeoutMs,
                                      MOZA_VALUE* resultValue) {
    (void)handle; (void)timeoutMs;
    shim_initialized = 1;
    shim_last_command_id = commandId;
    shim_last_arg_count = 0;

    if (arguments != NULL) {
        /* Container must be a MOZA_VT_LIST. */
        const MOZA_VALUE* items = arguments->data.listValue.items;
        uint32_t n = arguments->data.listValue.size;
        if (n > 64) n = 64;
        for (uint32_t i = 0; i < n; i++) {
            shim_last_args[i].type = items[i].type;
            shim_last_args[i].data.intValue = items[i].data.intValue;
            shim_last_arg_count++;
        }
    }

    if (resultValue != NULL) {
        resultValue->type = MOZA_VT_INT;
        resultValue->data.intValue = 0;
    }
    return MOZA_ERR_NO_ERROR;
}

MOZA_ERRNO Moza_DeviceParameterGetValueSync(MOZA_DEVICE_HANDLE handle, MOZA_PARAMETER_ID parameterId,
                                            int32_t timeoutMs, MOZA_VALUE* value) {
    (void)handle; (void)timeoutMs;
    shim_last_param_id = parameterId;
    value->type = MOZA_VT_INT;
    value->data.intValue = 1;                    /* FFB enabled */
    return MOZA_ERR_NO_ERROR;
}

static MOZA_VALUE shim_last_written_value = {0};

MOZA_ERRNO Moza_DeviceParameterSetValueSync(MOZA_DEVICE_HANDLE handle, MOZA_PARAMETER_ID parameterId,
                                            const MOZA_VALUE* value, int32_t timeoutMs,
                                            MOZA_VALUE* resultValue) {
    (void)handle; (void)timeoutMs;
    shim_last_param_id = parameterId;
    if (value != NULL) shim_last_written_value = *value;
    if (resultValue != NULL) {
        resultValue->type = MOZA_VT_UINT;
        resultValue->data.intValue = (value != NULL) ? value->data.intValue : 0;
    }
    return MOZA_ERR_NO_ERROR;
}

/* ============ Shim_* introspection (called by the test only) ============ */

int  Shim_Initialized(void)            { return shim_initialized; }
int  Shim_Shutdown(void)               { return shim_shutdown; }
int  Shim_LastCommandId(void)          { return (int)shim_last_command_id; }
const char* Shim_LastCommandName(void) { return shim_last_command_name; }
int  Shim_LastArgCount(void)           { return (int)shim_last_arg_count; }
int  Shim_LastArgType(int i)           { return (i >= 0 && i < (int)shim_last_arg_count) ? (int)shim_last_args[i].type : -1; }
long long Shim_LastArgValue(int i)     { return (i >= 0 && i < (int)shim_last_arg_count) ? (long long)shim_last_args[i].data.intValue : 0LL; }
int  Shim_LastParamId(void)            { return (int)shim_last_param_id; }
int  Shim_LastWrittenParamType(void)   { return (int)shim_last_written_value.type; }
long long Shim_LastWrittenParamValue(void) { return (long long)shim_last_written_value.data.intValue; }
void Shim_Reset(void) {
    shim_initialized = 0; shim_shutdown = 0; shim_last_command_id = -1;
    shim_last_command_name[0] = 0; shim_last_arg_count = 0;
    shim_last_param_id = -1; shim_last_written_value.type = 0; shim_last_written_value.data.intValue = 0;
}