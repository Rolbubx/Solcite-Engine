// The C side of Solcite's scripts. The editor includes it in every .c script by itself:
// an #include "solcite.h" of your own is allowed but not needed.
#ifndef SOLCITE_H
#define SOLCITE_H

#include <stdarg.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>

#if defined(_WIN32)
#define SOL_EXPORT __declspec(dllexport)
#else
#define SOL_EXPORT __attribute__((visibility("default")))
#endif

typedef int32_t sol_object;
typedef struct { float x, y; } sol_vec2;
typedef struct { float x, y, z; } sol_vec3;
typedef struct { float x, y, z, w; } sol_vec4;
typedef struct { float r, g, b, a; } sol_color;

// The object the script is on.
#define SOL_SELF ((sol_object)0)
// No object: what a search that finds nothing gives.
#define SOL_NONE ((sol_object)-1)

// ---- parameters ----

// SOL_PARAMS( float speed = 5.0f; SOL_PRIV float timer = 0.0f; )
// Each object has its own values; they show in the Inspector and are saved, except the SOL_PRIV ones.
// The engine reads the block before compiling, so these two are only here for other tools (an IDE, clangd).
#define SOL_PARAMS(...) __VA_ARGS__
#define SOL_PRIV

// ---- memory ----

#define SOL_KB(n) ((uint64_t)(n) * 1024u)
#define SOL_MB(n) ((uint64_t)(n) * 1024u * 1024u)

// SOL_MIN_REQ_MEM(SOL_MB(1)) at the top of the file: the bytes of SOL_MEM each object gets (at least 64 KB).
#define SOL_MIN_REQ_MEM(bytes) SOL_EXPORT const uint64_t sol__required_memory = (bytes);

// The object's memory: where it is, its size, and how much of it is allocated.
typedef struct { uint8_t* data; uint64_t size; uint64_t used; } sol_memory;
SOL_EXPORT extern sol_memory SOL_MEM;   // exported here too: Visual Studio refuses it on the definition alone

// size + plus bytes under a name, full of zeros. The same name gives the same block again. NULL when there is no room.
#define SOL_MEM_ALLOC(size, plus, name) sol__api->mem_alloc((name), (int64_t)(size) + (int64_t)(plus))
#define SOL_MEM_GET(name) sol__api->mem_get(name)
#define SOL_MEM_FREE(name) sol__api->mem_free(name)

// ---- the hooks your script can define (all optional) ----

// Once, right before the first update (OnStart in C#).
SOL_EXPORT void SOL_ON_LOAD(void);
// Every frame while the scene runs; dt is in seconds (OnUpdate in C#).
SOL_EXPORT void SOL_ON_UPDATE(float dt);
// Before every physics step, 60 times a second (OnFixedUpdate): the place to push a body.
SOL_EXPORT void SOL_ON_FIXED_UPDATE(float dt);
// Every frame after every object's update (OnLateUpdate): the place for cameras that follow something.
SOL_EXPORT void SOL_ON_LATE_UPDATE(float dt);
// The object's body started or stopped touching another (both need sol_add_body or a Rigidbody for one of them).
SOL_EXPORT void SOL_ON_COLLISION_ENTER(sol_object other, sol_vec3 normal);
SOL_EXPORT void SOL_ON_COLLISION_EXIT(sol_object other);
// The same with a trigger (sol_body_set_is_trigger).
SOL_EXPORT void SOL_ON_TRIGGER_ENTER(sol_object other);
SOL_EXPORT void SOL_ON_TRIGGER_EXIT(sol_object other);
// The object is destroyed, or the scene stops (OnDestroy).
SOL_EXPORT void SOL_ON_DESTROY(void);

// ---- the engine's API ----

typedef struct {
    void (*log)(int32_t level, const char* text);
    void (*rotate)(sol_object object, float x, float y, float z);
    void (*translate)(sol_object object, float x, float y, float z);
    void (*get_position)(sol_object object, sol_vec3* position);
    void (*set_position)(sol_object object, float x, float y, float z);
    void* (*mem_alloc)(const char* name, int64_t size);
    void* (*mem_get)(const char* name);
    void (*mem_free)(const char* name);
} sol__api_table;

extern const sol__api_table* sol__api;

// Turns around the object's own axes, in degrees (Self.RotateX/Y/Z in C#).
static inline void sol_rotate_x(sol_object o, float degrees) { sol__api->rotate(o, degrees, 0.0f, 0.0f); }
static inline void sol_rotate_y(sol_object o, float degrees) { sol__api->rotate(o, 0.0f, degrees, 0.0f); }
static inline void sol_rotate_z(sol_object o, float degrees) { sol__api->rotate(o, 0.0f, 0.0f, degrees); }

static inline void sol_translate(sol_object o, float x, float y, float z) { sol__api->translate(o, x, y, z); }
static inline sol_vec3 sol_get_position(sol_object o) { sol_vec3 p = { 0.0f, 0.0f, 0.0f }; sol__api->get_position(o, &p); return p; }
static inline void sol_set_position(sol_object o, float x, float y, float z) { sol__api->set_position(o, x, y, z); }

// The console, with printf's formats: sol_log("speed = %.2f", speed);
static inline void sol__write(int32_t level, const char* format, va_list arguments)
{
    char text[1024];
    vsnprintf(text, sizeof text, format, arguments);
    sol__api->log(level, text);
}
static inline void sol_log(const char* format, ...) { va_list a; va_start(a, format); sol__write(0, format, a); va_end(a); }
static inline void sol_warn(const char* format, ...) { va_list a; va_start(a, format); sol__write(1, format, a); va_end(a); }
static inline void sol_error(const char* format, ...) { va_list a; va_start(a, format); sol__write(2, format, a); va_end(a); }

// Keyboard, mouse, objects, physics and the rest of the C# API: written by the engine from its own code.
#include "solcite_api.h"

#endif
