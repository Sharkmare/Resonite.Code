import argparse
import ctypes
import ntpath
import pathlib
import subprocess
import sys

TEST_HOSTS = {"testhost.exe", "testhost.x86.exe"}
HTTP_SYS_PID = 4
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
UNBOUND_REMOTES = {"0.0.0.0:0", "[::]:0", "*:*"}
REPOSITORY = pathlib.Path(__file__).resolve().parents[1]


def is_loopback(endpoint):
    return endpoint.startswith(("127.", "[::1]", "[::ffff:127."))


def parse_netstat(text):
    """Each socket as (protocol, local, remote, pid)."""
    sockets = []
    for line in text.splitlines():
        fields = line.split()
        if len(fields) >= 4 and fields[0] in ("TCP", "UDP"):
            sockets.append((fields[0], fields[1], fields[2], int(fields[-1])))
    return sockets


def beyond_loopback(socket):
    protocol, local, remote, _ = socket
    if not is_loopback(local):
        return True
    return protocol == "TCP" and remote not in UNBOUND_REMOTES and not is_loopback(remote)


def netstat():
    return parse_netstat(subprocess.run(["netstat", "-ano"], capture_output=True, text=True).stdout)


def image_path(pid):
    kernel = ctypes.windll.kernel32
    handle = kernel.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not handle:
        return ""
    path = ctypes.create_unicode_buffer(32768)
    length = ctypes.c_ulong(len(path))
    found = kernel.QueryFullProcessImageNameW(handle, 0, path, ctypes.byref(length))
    kernel.CloseHandle(handle)
    return path.value if found else ""


def is_our_test_host(path):
    """Leaves out test hosts other checkouts started."""
    return ntpath.basename(path).lower() in TEST_HOSTS and pathlib.Path(path).resolve().is_relative_to(REPOSITORY)


def http_listeners(sockets):
    return {local for protocol, local, remote, pid in sockets if pid == HTTP_SYS_PID and protocol == "TCP" and remote in UNBOUND_REMOTES}


def watch(command):
    """Returns the exit code, the test hosts' sockets and new http.sys listeners."""
    before = netstat()
    listeners_before = http_listeners(before)
    # A test host that already has a socket belongs to another run.
    others = {pid for *_, pid in before}
    seen, listeners, hosts = set(), set(), set()
    process = subprocess.Popen(command)
    while process.poll() is None:
        sockets = netstat()
        for pid in {pid for *_, pid in sockets} - hosts - others:
            # Asked again until it has a name, since a process id can turn up before its image can be read.
            path = image_path(pid)
            if path and is_our_test_host(path):
                hosts.add(pid)
            elif path:
                others.add(pid)
        seen |= {socket for socket in sockets if socket[3] in hosts}
        listeners |= http_listeners(sockets) - listeners_before
    return process.returncode, seen, {local for local in listeners if not is_loopback(local)}


def main():
    parser = argparse.ArgumentParser(description="Run a test command and fail when a test host's socket reaches beyond loopback.")
    parser.add_argument("command", nargs=argparse.REMAINDER, help="-- COMMAND ...")
    command = parser.parse_args().command
    command = command[1:] if command[:1] == ["--"] else command
    if not command:
        parser.error("no command to run")
    if sys.platform != "win32":
        print("loopback_only: the socket table is read on Windows only; running unwatched")
        return subprocess.run(command).returncode

    code, seen, listeners = watch(command)
    exposed = sorted(socket for socket in seen if beyond_loopback(socket))
    for protocol, local, remote, pid in exposed:
        print(f"loopback_only: {protocol} {local} -> {remote} (test host {pid}) reaches beyond loopback")
    for local in sorted(listeners):
        print(f"loopback_only: http.sys began listening on {local} during the run")
    print(f"loopback_only: {len(seen)} test host sockets seen, {len(exposed)} beyond loopback, {len(listeners)} new http.sys listeners")
    if code:
        return code
    if not seen:
        print("loopback_only: no socket was seen, so nothing was checked")
        return 1
    return 1 if exposed or listeners else 0


if __name__ == "__main__":
    sys.exit(main())
