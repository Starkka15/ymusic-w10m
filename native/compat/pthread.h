/* Minimal pthread subset over Win32 primitives for the vendored QuickJS sources (MSVC target). */
#ifndef YMW_PTHREAD_H
#define YMW_PTHREAD_H
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <time.h>
#include <errno.h>

typedef SRWLOCK pthread_mutex_t;
typedef CONDITION_VARIABLE pthread_cond_t;
typedef INIT_ONCE pthread_once_t;
#define PTHREAD_MUTEX_INITIALIZER SRWLOCK_INIT
#define PTHREAD_ONCE_INIT INIT_ONCE_STATIC_INIT

static inline int pthread_mutex_init(pthread_mutex_t *m, void *attr) { (void)attr; InitializeSRWLock(m); return 0; }
static inline int pthread_mutex_destroy(pthread_mutex_t *m) { (void)m; return 0; }
static inline int pthread_mutex_lock(pthread_mutex_t *m) { AcquireSRWLockExclusive(m); return 0; }
static inline int pthread_mutex_unlock(pthread_mutex_t *m) { ReleaseSRWLockExclusive(m); return 0; }
static inline int pthread_cond_init(pthread_cond_t *c, void *attr) { (void)attr; InitializeConditionVariable(c); return 0; }
static inline int pthread_cond_destroy(pthread_cond_t *c) { (void)c; return 0; }
static inline int pthread_cond_signal(pthread_cond_t *c) { WakeConditionVariable(c); return 0; }
static inline int pthread_cond_wait(pthread_cond_t *c, pthread_mutex_t *m)
{
    return SleepConditionVariableSRW(c, m, INFINITE, 0) ? 0 : EINVAL;
}
static inline int pthread_cond_timedwait(pthread_cond_t *c, pthread_mutex_t *m, const struct timespec *abs)
{
    struct timespec now;
    long long ms;
    timespec_get(&now, TIME_UTC);
    ms = ((long long)abs->tv_sec - (long long)now.tv_sec) * 1000 + (abs->tv_nsec - now.tv_nsec) / 1000000;
    if (ms < 0) ms = 0;
    if (SleepConditionVariableSRW(c, m, (DWORD)ms, 0)) return 0;
    return GetLastError() == ERROR_TIMEOUT ? ETIMEDOUT : EINVAL;
}
static BOOL CALLBACK ymw_once_tramp(PINIT_ONCE once, PVOID param, PVOID *ctx)
{
    (void)once; (void)ctx;
    ((void (*)(void))param)();
    return TRUE;
}
static inline int pthread_once(pthread_once_t *once, void (*fn)(void))
{
    InitOnceExecuteOnce(once, ymw_once_tramp, (PVOID)fn, NULL);
    return 0;
}
#endif
