/* Native smoke test: boots a bundle with a host that refuses every open. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "quickjs_native.h"

static int cb(void *user, int op, uint32_t id, const uint8_t *data, size_t len)
{
    (void)user;
    if (op == QJS_OP_LOG) { fprintf(stderr, "[js %u] %.*s\n", id, (int)len, (const char *)data); return 0; }
    fprintf(stderr, "[op %d id %u] %.*s\n", op, id, op == QJS_OP_OPEN ? (int)len : 0, (const char *)data);
    return op == QJS_OP_OPEN ? -1 : 0;
}

int main(int argc, char **argv)
{
    FILE *f;
    long n;
    char *script, *err = NULL;
    QjsEngine *e;
    int is_error = 0;
    char *r;
    fprintf(stderr, "create\n");
    e = qjs_create(41, NULL, cb, NULL);
    fprintf(stderr, "created %p\n", (void *)e);
    r = qjs_eval_sync(e, "1+2", "t.js", &is_error);
    fprintf(stderr, "eval -> %s (err=%d)\n", r ? r : "(null)", is_error);
    if (argc < 2) return 0;
    f = fopen(argv[1], "rb");
    if (!f) { perror("open"); return 1; }
    fseek(f, 0, SEEK_END); n = ftell(f); fseek(f, 0, SEEK_SET);
    script = malloc(n + 1);
    fread(script, 1, n, f); script[n] = 0; fclose(f);
    fprintf(stderr, "eval engine (%ld bytes)\n", n);
    if (qjs_eval_engine(e, script, &err) != 0) { fprintf(stderr, "engine failed: %s\n", err); return 1; }
    fprintf(stderr, "engine ok\n");
    qjs_close(e);
    return 0;
}
