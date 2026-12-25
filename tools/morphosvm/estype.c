/*
 * estype: copies text to the MorphOS debug output, which the kernel sends to the serial port; QEMU writes that to its serial
 * file. Part of the E# morphos run harness (tools/morphosvm).
 *
 *   estype            copies standard input (used as "program | estype"), each line prefixed with "ES: "
 *   estype FILE       copies a file the same way
 *   estype -t TEXT    writes TEXT as one line, without the prefix (start/end markers)
 *   estype -f FILE STOP [TEXT]
 *                     follows FILE while another program appends to it: each new line goes out with the prefix as soon
 *                     as it is there; once the file STOP exists, the rest is copied, then TEXT (without the prefix)
 *
 * The run harness uses -f: the MorphOS pipe ("a | b") hands over the first program's output only when that program ends
 * (seen in the VM: two lines four seconds apart arrived together), so a program that prints SHOT and waits for input would
 * never be seen in time. The program's output goes to a file in RAM: instead, which this follower reads as it grows.
 *
 * Each line goes out with RawPutChar while interrupts are disabled, so no other debug output lands in the middle of it. The
 * kernel puts a time stamp ("12.345| ") in front of every line; the host removes it. The prefix lets the host tell program
 * lines from kernel and driver messages that share the port.
 */
#include <proto/exec.h>
#include <proto/dos.h>
#include <string.h>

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

int main(int argc, char **argv)
{
    static char line[4096];
    BPTR in;
    int first;

    if (argc > 2 && strcmp(argv[1], "-t") == 0)
    {
        out("", argv[2]);
        return 0;
    }
    if (argc > 3 && strcmp(argv[1], "-f") == 0) return follow(argv[2], argv[3], argc > 4 ? argv[4] : NULL);
    in = argc > 1 ? Open((CONST_STRPTR)argv[1], MODE_OLDFILE) : Input();
    if (in == 0)
    {
        out("estype: cannot open ", argv[1]);
        return 10;
    }
    first = argc == 1;
    while (FGets(in, (STRPTR)line, sizeof line - 1) != NULL)
    {
        /* The MorphOS shell's pipe ("a | b") delivers one empty line before the first command's output (seen with Echo; a
           redirect to a file has none), so standard input drops exactly that line, as the os4 estype does. */
        if (first)
        {
            first = 0;
            if (strcmp(line, "\n") == 0) continue;
        }
        out("ES: ", line);
    }
    if (argc > 1) Close(in);
    return 0;
}
