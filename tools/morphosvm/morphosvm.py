#!/usr/bin/env python3
"""Helpers for the MorphOS (Pegasos II) QEMU VM that `esharp run/test --target morphos` boots. Run with `python3 -I`.

  morphosvm.py check                       check the VM directory (ESHARP_MORPHOS_VM) and the host tools
  morphosvm.py start [--write] [--iso F]   boot the VM with its screen on VNC 127.0.0.1:5902 (Ctrl+C stops it); without
                                           --write it runs on a throwaway overlay, so mos.img is not changed
  morphosvm.py install-hook [--docker IMG] one time: add the E# test hook to S:User-Startup in mos.img (see README.md)
  morphosvm.py remove-hook [--docker IMG]  put back the S:User-Startup saved by install-hook

The VM directory holds your own MorphOS files (never copy them into the repo): see README.md for the layout.
install-hook and remove-hook boot the VM on an overlay, type one command into Ambient's Execute Command requester through
QEMU's QMP socket, check the result on the serial output, copy mos.img to a backup next to it, and only then merge the
overlay into mos.img (qemu-img commit). A second boot of the new image checks S:User-Startup.
start, install-hook and remove-hook take /tmp/esharp-morphosvm.lock, like esharp run/test --target morphos, and wait for it.
"""
import contextlib, fcntl, json, os, shutil, signal, socket, subprocess, sys, tempfile, time

HERE = os.path.dirname(os.path.abspath(__file__))
DEFAULT_IMAGE = 'esharp-amiga-toolchain'
# The marker is printed after the changed files were written; the filesystem and the virtual disk then get this long (the
# script waits, and so does the host) before QMP's quit, which is a power-off with no shutdown.
FLUSH_SECS = 15
# Ambient is up in under 45 s from a fresh start; the first try at the Execute Command requester waits this long.
DESKTOP_SECS = 60
LOCK_FILE = '/tmp/esharp-morphosvm.lock'


def _terminate(signum, frame):
    raise SystemExit(128 + signum)   # so the finally blocks run and no qemu is left behind


for _sig in (signal.SIGTERM, signal.SIGHUP):
    signal.signal(_sig, _terminate)


def die(msg):
    print('morphosvm: ' + msg, file=sys.stderr)
    sys.exit(1)


@contextlib.contextmanager
def vm_lock():
    """The lock `esharp run/test --target morphos` takes for a run (flock on the same file)."""
    f = open(LOCK_FILE, 'a+')
    said = False
    try:
        while True:
            try:
                fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
                break
            except OSError:
                if not said:
                    print('morphosvm: waiting for another morphos run to finish...', file=sys.stderr)
                    said = True
                time.sleep(2)
        yield
    finally:
        f.close()


def vm_dir():
    d = os.environ.get('ESHARP_MORPHOS_VM')
    if not d:
        die('set ESHARP_MORPHOS_VM to your MorphOS VM dir (see tools/morphosvm/README.md)')
    d = os.path.abspath(os.path.expanduser(d))
    missing = [f for f in ('boot.img', 'mos.img') if not os.path.isfile(os.path.join(d, f))]
    if missing:
        die(f'{d} lacks {", ".join(missing)} (see tools/morphosvm/README.md)')
    return d


def vm_busy(vm):
    """PIDs of running qemu-system-ppc processes that use this VM directory (only one VM at a time may use mos.img)."""
    pids = []
    for pid in os.listdir('/proc'):
        if not pid.isdigit():
            continue
        try:
            with open(f'/proc/{pid}/cmdline', 'rb') as f:
                args = f.read().split(b'\0')
        except OSError:
            continue
        if not args or os.path.basename(args[0]) != b'qemu-system-ppc':
            continue
        try:
            cwd = os.readlink(f'/proc/{pid}/cwd')
        except OSError:
            cwd = ''
        if cwd == vm or any(vm.encode() in a for a in args):
            pids.append(int(pid))
    return pids


def data_dirs(vm):
    """QEMU data dirs (-L): the VM's qemu-data (pegasos2.dtb when the QEMU package lacks it), ESHARP_QEMU_DATA, the system's."""
    dirs = [os.path.join(vm, 'qemu-data')]
    if os.environ.get('ESHARP_QEMU_DATA'):
        dirs.append(os.path.abspath(os.path.expanduser(os.environ['ESHARP_QEMU_DATA'])))
    return [d for d in dirs if os.path.isdir(d)] + ['/usr/share/qemu']


def qemu_args(vm, disk, disk_format, iso, serial, qmp, vnc=True):
    a = ['qemu-system-ppc']
    for d in data_dirs(vm):
        a += ['-L', d]
    a += ['-M', 'pegasos2,audiodev=snd0', '-m', '1024', '-kernel', os.path.join(vm, 'boot.img'),
          '-drive', f'if=none,id=hd,file={disk},format={disk_format}', '-device', 'ide-hd,drive=hd,bus=ide.0']
    if iso:
        a += ['-drive', f'if=none,id=cd,file={iso},format=raw,media=cdrom,readonly=on', '-device', 'ide-cd,drive=cd,bus=ide.1']
    a += ['-device', 'ati-vga,romfile=,guest_hwcursor=true',
          '-device', 'pci-ohci,id=ohci', '-device', 'usb-tablet,bus=ohci.0', '-device', 'usb-kbd,bus=ohci.0',
          '-audiodev', 'none,id=snd0',     # the AC97 needs a backend that takes its samples (issue #199)
          '-rtc', 'base=localtime',
          '-display', 'vnc=127.0.0.1:2' if vnc else 'none',
          '-qmp', 'unix:' + qmp + ',server,nowait', '-serial', 'file:' + serial]
    return a


class Qmp:
    """QEMU's QMP socket: key events and quit."""
    KEYS = {' ': 'spc', ':': 'shift-semicolon', '.': 'dot', '/': 'slash', '-': 'minus', '_': 'shift-minus',
            '>': 'shift-dot', '"': 'shift-apostrophe', '=': 'equal'}

    def __init__(self, path, timeout=20):
        deadline = time.time() + timeout
        while True:
            try:
                self.s = socket.socket(socket.AF_UNIX)
                self.s.connect(path)
                break
            except OSError:
                if time.time() > deadline:
                    raise
                time.sleep(0.5)
        self.f = self.s.makefile('rw')
        self.read()
        self.cmd('qmp_capabilities')

    def read(self):
        while True:
            m = json.loads(self.f.readline())
            if 'event' not in m:
                return m

    def cmd(self, name, **args):
        self.f.write(json.dumps({'execute': name, 'arguments': args} if args else {'execute': name}) + '\n')
        self.f.flush()
        return self.read()

    def key(self, combo):
        """combo like 'meta_r-e': keys held down in order, released in reverse."""
        keys = combo.split('-')
        for k in keys:
            self.cmd('input-send-event', events=[{'type': 'key', 'data': {'down': True, 'key': {'type': 'qcode', 'data': k}}}])
        time.sleep(0.08)
        for k in reversed(keys):
            self.cmd('input-send-event', events=[{'type': 'key', 'data': {'down': False, 'key': {'type': 'qcode', 'data': k}}}])
        time.sleep(0.06)

    def type(self, text):
        for ch in text:
            self.key(self.KEYS.get(ch) or ('shift-' + ch.lower() if ch.isupper() else ch))


def build_estype(work, image):
    """Compiles estype.c into work/cd/estype (ppc-morphos-gcc on this machine, else in the toolchain image)."""
    src = os.path.join(HERE, 'estype.c')
    if shutil.which('ppc-morphos-gcc'):
        subprocess.run(['ppc-morphos-gcc', '-noixemul', '-O2', '-o', os.path.join(work, 'cd', 'estype'), src], check=True)
        return
    shutil.copy(src, os.path.join(work, 'estype.c'))
    subprocess.run(['docker', 'run', '--rm', '--user', f'{os.getuid()}:{os.getgid()}', '-v', f'{work}:/w', '-w', '/w', image,
                    'ppc-morphos-gcc', '-noixemul', '-O2', '-o', 'cd/estype', 'estype.c'], check=True)


def make_iso(cd, iso, image):
    for f in os.listdir(cd):
        os.chmod(os.path.join(cd, f), 0o755)   # Rock Ridge modes become the protection bits: executable
    tool = shutil.which('genisoimage') or shutil.which('xorrisofs') or shutil.which('mkisofs')
    if tool:
        subprocess.run([tool, '-quiet', '-R', '-V', 'ESTEST', '-o', iso, cd], check=True)
        return
    d = os.path.dirname(iso)
    subprocess.run(['docker', 'run', '--rm', '--user', f'{os.getuid()}:{os.getgid()}', '-v', f'{d}:/w', '-w', '/w', image,
                    'genisoimage', '-quiet', '-R', '-V', 'ESTEST', '-o', os.path.basename(iso), os.path.relpath(cd, d)], check=True)


# The hook is appended to S:User-Startup between the BEGIN/END ESHARP-TEST comment lines. The MorphOS Startup-Sequence runs
# S:User-Startup (with its output to NIL:) just before LoadWB, so the program runs before Ambient starts, as on os4. With no
# volume ESTEST: (or no ESTEST:autorun on it) it does nothing; Assign EXISTS does not ask for a missing volume.
HOOK = [
    ';BEGIN ESHARP-TEST (E# morphos test harness hook, see tools/morphosvm/README.md in the E# repo)',
    'Assign >NIL: ESTEST: EXISTS',
    'If NOT WARN',
    '  If EXISTS ESTEST:autorun',
    '    Execute ESTEST:autorun',
    '  EndIf',
    'EndIf',
    ';END ESHARP-TEST',
]

INSTALL = ['; Adds the E# test hook to S:User-Startup (the old file is kept as S:User-Startup.pre-esharp)',
           'FailAt 21',
           'Search >NIL: S:User-Startup "BEGIN ESHARP-TEST"',
           'If NOT WARN',
           '  ESTEST:estype -t "ESHARP-HOOK already installed"',
           '  Quit',
           'EndIf',
           'Copy S:User-Startup S:User-Startup.pre-esharp CLONE',
           'Echo >>S:User-Startup ""'] + \
          [f'Echo >>S:User-Startup "{line}"' for line in HOOK] + \
          ['ESTEST:estype S:User-Startup', 'Wait %d SECS' % FLUSH_SECS, 'ESTEST:estype -t "ESHARP-HOOK installed"']

REMOVE = ['; Puts back the S:User-Startup that install-hook saved',
          'FailAt 21',
          'If NOT EXISTS S:User-Startup.pre-esharp',
          '  ESTEST:estype -t "ESHARP-HOOK no saved copy, nothing changed"',
          '  Quit',
          'EndIf',
          'Copy S:User-Startup.pre-esharp S:User-Startup CLONE',
          'Delete >NIL: S:User-Startup.pre-esharp',
          'ESTEST:estype S:User-Startup',
          'Wait %d SECS' % FLUSH_SECS,
          'ESTEST:estype -t "ESHARP-HOOK removed"']

# After the commit, a boot of the new mos.img (on a fresh overlay) looks for the hook once more.
VERIFY = ['FailAt 21',
          'Search >NIL: S:User-Startup "BEGIN ESHARP-TEST"',
          'If WARN',
          '  ESTEST:estype -t "ESHARP-HOOK verify absent"',
          'Else',
          '  ESTEST:estype -t "ESHARP-HOOK verify present"',
          'EndIf']


def boot_script(vm, base, script, done_words, image, work):
    """Boots an overlay of `base` with a CD holding `script` (named change), types Execute into Ambient's Execute Command
    requester, and waits for an ESHARP-HOOK <word> line. Returns (word or None, serial log, overlay path); a confirmed change
    stays flushed for FLUSH_SECS before the quit. The overlay is left for the caller (qemu-img commit)."""
    cd = os.path.join(work, 'cd')
    shutil.rmtree(cd, ignore_errors=True)
    os.mkdir(cd)
    build_estype(work, image)
    with open(os.path.join(cd, 'change'), 'w') as f:
        f.write('\n'.join(script) + '\n')
    iso = os.path.join(work, 'estest.iso')
    make_iso(cd, iso, image)
    overlay = os.path.join(work, 'overlay-%d.qcow2' % int(time.time() * 1000))
    subprocess.run(['qemu-img', 'create', '-q', '-f', 'qcow2', '-b', base, '-F', 'raw', overlay], check=True)
    serial, qmp = os.path.join(work, 'serial-%d.log' % int(time.time() * 1000)), os.path.join(work, 'qmp.sock')
    q = subprocess.Popen(qemu_args(vm, overlay, 'qcow2', iso, serial, qmp, vnc=False), stdin=subprocess.DEVNULL)
    result = None
    try:
        m = Qmp(qmp)
        print(f'morphosvm: booting (under 45 s to Ambient; first try after {DESKTOP_SECS} s)...')
        time.sleep(DESKTOP_SECS)
        for attempt in range(3):
            m.key('meta_r-e')     # Ambient: Execute Command
            time.sleep(2)
            m.key('meta_r-x')     # clear the field: the requester offers the last command again
            m.type('Execute >NIL: ESTEST:change')
            m.key('ret')
            deadline = time.time() + 30 + FLUSH_SECS
            while time.time() < deadline and result is None:
                time.sleep(1)
                text = open(serial, errors='replace').read()
                for w in done_words:
                    if 'ESHARP-HOOK ' + w in text:
                        result = w
            if result:
                break
        if result:
            time.sleep(FLUSH_SECS)   # the script already waited; this covers the host side of the virtual disk
        m.cmd('quit')
    finally:
        try:
            q.wait(20)
        except subprocess.TimeoutExpired:
            q.kill()
            q.wait()
    return result, open(serial, errors='replace').read(), overlay


def change_startup(script, done_words, image):
    vm = vm_dir()
    img = os.path.join(vm, 'mos.img')
    if vm_busy(vm):
        die('a qemu-system-ppc is using the VM already; stop it first (one VM at a time)')
    if not shutil.which('qemu-img'):
        die('qemu-img not found')
    work = tempfile.mkdtemp(prefix='esmos-', dir='/tmp')
    try:
        result, log, overlay = boot_script(vm, img, script, done_words, image, work)
        tail = log[max(0, log.find('ESHARP-HOOK') - 2000):] if 'ESHARP-HOOK' in log else log[-1500:]
        print(tail)
        if result is None:
            die('the change was not confirmed on the serial output; mos.img is unchanged')
        if result not in ('installed', 'removed'):
            print('morphosvm: nothing to change; mos.img is unchanged')
            return
        backup = img + '.bak-' + time.strftime('%Y%m%d-%H%M%S')
        subprocess.run(['cp', '--reflink=auto', '--sparse=always', img, backup], check=True)
        print(f'morphosvm: backup {backup}')
        subprocess.run(['qemu-img', 'commit', '-q', overlay], check=True)
        want = 'verify present' if result == 'installed' else 'verify absent'
        v, _, _ = boot_script(vm, img, VERIFY, ('verify present', 'verify absent'), image, work)
        if v != want:
            die(f'mos.img was updated but the check boot saw {v!r}, expected {want!r}; restore {backup} if the disk misbehaves')
        print(f'morphosvm: hook {result}; mos.img updated and checked by a second boot (backup {backup}; delete it when you are happy)')
    finally:
        shutil.rmtree(work, ignore_errors=True)


def start(args):
    vm = vm_dir()
    img = os.path.join(vm, 'mos.img')
    if vm_busy(vm):
        die('a qemu-system-ppc is using the VM already (one VM at a time)')
    iso = args[args.index('--iso') + 1] if '--iso' in args else None
    work = tempfile.mkdtemp(prefix='esmos-', dir='/tmp')
    try:
        disk, fmt = img, 'raw'
        if '--write' not in args:
            disk, fmt = os.path.join(work, 'overlay.qcow2'), 'qcow2'
            subprocess.run(['qemu-img', 'create', '-q', '-f', 'qcow2', '-b', img, '-F', 'raw', disk], check=True)
        serial = os.path.join(work, 'serial.log')
        print(f'morphosvm: VNC 127.0.0.1:5902, QMP {work}/qmp.sock, serial {serial}' +
              ('' if fmt == 'raw' else ' (overlay: mos.img stays unchanged)'))
        subprocess.run(qemu_args(vm, disk, fmt, iso, serial, os.path.join(work, 'qmp.sock')))
    except KeyboardInterrupt:
        pass
    finally:
        shutil.rmtree(work, ignore_errors=True)


def check():
    vm = vm_dir()
    ok = True
    for tool in ('qemu-system-ppc', 'qemu-img'):
        print(f'{tool}: {shutil.which(tool) or "MISSING"}')
        ok &= shutil.which(tool) is not None
    dtb = [d for d in data_dirs(vm) if os.path.isfile(os.path.join(d, 'dtb', 'pegasos2.dtb')) or os.path.isfile(os.path.join(d, 'pegasos2.dtb'))]
    print('pegasos2.dtb: ' + (dtb[0] if dtb else 'MISSING (put it in <vm>/qemu-data/dtb or name a dir with ESHARP_QEMU_DATA)'))
    ok &= bool(dtb)
    print('genisoimage: ' + (shutil.which('genisoimage') or shutil.which('xorrisofs') or 'not on the host (docker image used)'))
    print(f'VM dir: {vm}')
    busy = vm_busy(vm)
    print('VM in use by qemu pid ' + ', '.join(map(str, busy)) if busy else 'VM: not running')
    sys.exit(0 if ok else 1)


def main(argv):
    if not argv or argv[0] in ('-h', '--help'):
        print(__doc__)
        return
    image = argv[argv.index('--docker') + 1] if '--docker' in argv else DEFAULT_IMAGE
    if argv[0] == 'check':
        check()
    elif argv[0] == 'start':
        with vm_lock():
            start(argv[1:])
    elif argv[0] == 'install-hook':
        with vm_lock():
            change_startup(INSTALL, ('installed', 'already installed'), image)
    elif argv[0] == 'remove-hook':
        with vm_lock():
            change_startup(REMOVE, ('removed', 'no saved copy'), image)
    else:
        die(f'unknown command {argv[0]!r} (see --help)')


if __name__ == '__main__':
    main(sys.argv[1:])
