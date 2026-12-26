/* Force-included ahead of every vendored C file built for the MSVC target. */
#ifndef YMW_COMPAT_H
#define YMW_COMPAT_H
#include <stddef.h>
#include <stdint.h>
#include <malloc.h>
#include <BaseTsd.h>
#ifndef _SSIZE_T_DEFINED
#define _SSIZE_T_DEFINED
typedef SSIZE_T ssize_t;
#endif
#ifndef alloca
#define alloca _alloca
#endif
#define strdup _strdup
#ifndef PATH_MAX
#define PATH_MAX 260
#endif
#endif
