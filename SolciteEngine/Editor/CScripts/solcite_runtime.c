// Built into every C script: receives the engine's API when the library is loaded.
#include "solcite.h"

const sol__api_table* sol__api;

SOL_EXPORT sol_memory SOL_MEM;

SOL_EXPORT void sol__bind(const sol__api_table* api) { sol__api = api; }

void* const* sol__functions;

SOL_EXPORT void sol__bind_api(void* const* functions) { sol__functions = functions; }
