#include <stdlib.h>
#include "quickjs.h"
#include "predict.inc"

#ifdef _WIN32
#define EXPORT __declspec(dllexport)
#else
#define EXPORT __attribute__((visibility("default")))
#endif

extern const unsigned char galaxy_data[];

typedef struct {
    JSContext *ctx;
    JSValue predict;
    const char *result;
} Predictor;

EXPORT void pege_close_v1(Predictor *p)
{
    JSContext *ctx = p->ctx;
    JSRuntime *rt = JS_GetRuntime(ctx);
    JS_UpdateStackTop(rt);
    JS_FreeCString(ctx, p->result);
    JS_FreeValue(ctx, p->predict);
    JS_FreeContext(ctx);
    JS_FreeRuntime(rt);
    free(p);
}

static uint32_t payload_crc(void)
{
    uint32_t table[256];
    for (uint32_t i = 0; i < 256; ++i) {
        uint32_t value = i;
        for (int bit = 0; bit < 8; ++bit)
            value = (value >> 1) ^ (0xedb88320u & -(value & 1u));
        table[i] = value;
    }
    uint32_t crc = UINT32_MAX;
    for (size_t i = 4; i < GALAXY_SIZE; ++i)
        crc = (crc >> 8) ^ table[(crc ^ galaxy_data[i]) & 255];
    return ~crc;
}

EXPORT Predictor *pege_open_v1(void)
{
    JSRuntime *rt = JS_NewRuntime();
    if (!rt) return NULL;
    JSContext *ctx = JS_NewContext(rt);
    if (!ctx) {
        JS_FreeRuntime(rt);
        return NULL;
    }
    JSValue program = JS_ReadObject(ctx, engine, engine_size, JS_READ_OBJ_BYTECODE);
    if (JS_IsException(program)) goto fail;
    JSValue result = JS_EvalFunction(ctx, program);
    if (JS_IsException(result)) goto fail;
    JS_FreeValue(ctx, result);
    JSValue data = JS_NewArrayBuffer(ctx, (uint8_t *)galaxy_data, GALAXY_SIZE, NULL, NULL, 0);
    if (JS_IsException(data)) goto fail;
    JSValue global = JS_GetGlobalObject(ctx);
    JS_SetPropertyStr(ctx, global, "payloadCrc", JS_NewUint32(ctx, payload_crc()));
    JSValue create = JS_GetPropertyStr(ctx, global, "createPredictor");
    JSValue predict = JS_Call(ctx, create, JS_UNDEFINED, 1, &data);
    JS_FreeValue(ctx, data);
    JS_FreeValue(ctx, create);
    JS_FreeValue(ctx, global);
    Predictor *p = JS_IsFunction(ctx, predict) ? calloc(1, sizeof(*p)) : NULL;
    if (p) {
        p->ctx = ctx;
        p->predict = predict;
        return p;
    }
    JS_FreeValue(ctx, predict);
fail:
    JS_FreeContext(ctx);
    JS_FreeRuntime(rt);
    return NULL;
}

// The caller serializes calls. The UTF-8 result lives until the next call or close.
static const char *query(Predictor *p, int64_t address, const char *name, int search)
{
    JSContext *ctx = p->ctx;
    JS_UpdateStackTop(JS_GetRuntime(ctx));
    JS_FreeCString(ctx, p->result);
    JSValue args[] = { JS_NewBigInt64(ctx, address), JS_NewString(ctx, name), JS_NewBool(ctx, search) };
    JSValue result = JS_Call(ctx, p->predict, JS_UNDEFINED, 3, args);
    JS_FreeValue(ctx, args[0]);
    JS_FreeValue(ctx, args[1]);
    p->result = JS_IsString(result) ? JS_ToCString(ctx, result) : NULL;
    JS_FreeValue(ctx, result);
    return p->result;
}

EXPORT const char *pege_predict_v1(Predictor *p, int64_t address, const char *name)
{
    return query(p, address, name, 0);
}

EXPORT const char *pege_search_v1(Predictor *p, int64_t address, const char *name)
{
    return query(p, address, name, 1);
}
