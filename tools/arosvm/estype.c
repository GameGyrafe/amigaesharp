/*
 * estype: copies text to the AROS debug output, which the pc kernel started with debug=serial sends to the first serial port;
 * QEMU writes that to its serial file. Part of the E# native AROS run harness (tools/arosvm).
 *
 *   estype TEXT "..."                            writes the text as one line, without the prefix (start/end markers)
 *   estype FOLLOW FILE STOP STOPFILE [END "..."]  follows FILE while another program appends to it: each new line goes out
 *                                                prefixed "ES: " as soon as it is there; once STOPFILE exists, the rest is
 *                                                copied, then the END text (without the prefix)
 *
 * The arguments are read with dos.library's ReadArgs (the AmigaDOS way). There is no C library and no C startup code
 * (built with -nostartfiles -fno-toplevel-reorder: AROS starts a program at the start of its code, so the entry below must be
 * the first function in the file). The harness starts the follower with Run; built with the usual startup code, the follower
 * crashed in one boot out of four in the VM (an Illegal address access alert in exec's RemHead at the start of the Run
 * process, before it had sent a line). This entry needs only exec and dos.
 * Each line goes out with RawPutChar while interrupts are disabled, so no other debug output lands in the middle of it. The
 * prefix lets the host tell program lines from kernel and driver messages on the same port.
 */
#include <aros/asmcall.h>
#include <exec/execbase.h>
#include <dos/dosextens.h>
#include <dos/rdargs.h>
#include <proto/exec.h>
#include <proto/dos.h>

struct ExecBase *SysBase;
struct DosLibrary *DOSBase;

static int run(void);

/* The entry: AROS starts a program at the beginning of its code, with the argument string, its length and SysBase. */
__attribute__((used)) AROS_UFH3(LONG, estype_entry,
    AROS_UFHA(char *, argstr, A0), AROS_UFHA(ULONG, argsize, D0), AROS_UFHA(struct ExecBase *, sysbase, A6))
{
    AROS_USERFUNC_INIT
    LONG rc = 20;
    (void)argstr;
    (void)argsize;
    SysBase = sysbase;
    DOSBase = (struct DosLibrary *)OpenLibrary((CONST_STRPTR)"dos.library", 36);
    if (DOSBase != NULL)
    {
        rc = run();
        CloseLibrary((struct Library *)DOSBase);
    }
    return rc;
    AROS_USERFUNC_EXIT
}

static void out(const char *prefix, const char *text)
{
    Disable();
    while (*prefix) RawPutChar((UBYTE)*prefix++);
    while (*text && *text != '\n') RawPutChar((UBYTE)*text++);
    RawPutChar('\n');
    Enable();
}

static int follow(const char *path, const char *stop, const char *end)
{
    static char buf[4096], line[4096];
    int len = 0, stopping = 0;
    LONG n, i;
    BPTR fh = Open((CONST_STRPTR)path, MODE_OLDFILE), lock;

    if (fh == 0)
    {
        out("estype: cannot open ", path);
        return 10;
    }
    for (;;)
    {
        n = Read(fh, buf, sizeof buf);
        if (n > 0)
        {
            for (i = 0; i < n; i++)
            {
                if (buf[i] == '\n' || len == (int)sizeof line - 1)
                {
                    line[len] = 0;
                    out("ES: ", line);
                    len = 0;
                    if (buf[i] == '\n') continue;
                }
                line[len++] = buf[i];
            }
            continue;
        }
        if (n < 0 || stopping) break;
        /* The writer has finished once STOP exists; read once more until the end, so that nothing written before it is lost. */
        lock = Lock((CONST_STRPTR)stop, SHARED_LOCK);
        if (lock != 0)
        {
            UnLock(lock);
            stopping = 1;
            continue;
        }
        Delay(5);
    }
    if (len > 0)
    {
        line[len] = 0;
        out("ES: ", line);
    }
    Close(fh);
    if (end != NULL) out("", end);
    return 0;
}

static int run(void)
{
    SIPTR opts[4] = { 0, 0, 0, 0 };
    struct RDArgs *rda = ReadArgs((CONST_STRPTR)"TEXT/K,FOLLOW/K,STOP/K,END/K", opts, NULL);
    int rc = 20;

    if (rda == NULL)
    {
        out("", "estype: bad arguments (TEXT/K,FOLLOW/K,STOP/K,END/K)");
        return 20;
    }
    if (opts[0] != 0)
    {
        out("", (const char *)opts[0]);
        rc = 0;
    }
    else if (opts[1] != 0 && opts[2] != 0) rc = follow((const char *)opts[1], (const char *)opts[2], (const char *)opts[3]);
    else out("", "estype: TEXT or FOLLOW with STOP is needed");
    FreeArgs(rda);
    return rc;
}
