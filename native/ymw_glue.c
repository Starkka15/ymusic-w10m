/* W10M glue: runs the engine loop on a native thread with a stack QuickJS can recurse on. */
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <stdlib.h>

typedef void (__stdcall *YmwThreadFn)(void *arg);

struct YmwStart {
    YmwThreadFn fn;
    void *arg;
};

static DWORD WINAPI ymw_thread_main(LPVOID p)
{
    struct YmwStart s = *(struct YmwStart *)p;
    free(p);
    s.fn(s.arg);
    return 0;
}

/* Returns 0 when the thread started. [fn] runs on it until it returns. */
int ymw_run_thread(YmwThreadFn fn, void *arg, unsigned stack_bytes)
{
    struct YmwStart *s = (struct YmwStart *)malloc(sizeof(*s));
    HANDLE h;
    if (!s)
        return -1;
    s->fn = fn;
    s->arg = arg;
    h = CreateThread(NULL, stack_bytes, ymw_thread_main, s, STACK_SIZE_PARAM_IS_A_RESERVATION, NULL);
    if (!h) {
        free(s);
        return -1;
    }
    CloseHandle(h);
    return 0;
}
