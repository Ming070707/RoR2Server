"""RoR2 server-side return-path repair. No client component.
Only forward to the local game. Never add headers to UNet datagrams.
"""

import collections
import heapq
import itertools
import os
import secrets
import selectors
import socket
import struct
import time

now = time.monotonic
bind = os.getenv("ROR2_BIND", "127.0.0.1")
target = (bind, int(os.getenv("ROR2_GAME_PORT", "27015")))
reference = os.getenv("ROR2_REFERENCE", "")
trial = os.getenv("ROR2_REPAIR_TRIAL") == "1"
if trial:
    target = (bind, 28212)
# The public outage measured on this host lasts about 150-165 ms.
# Wait one probe interval plus a safety margin. A successful echo
# can end the hold sooner. 28217 waits for confirmation in the lab.
deadline = 0.199
offline_timeout = 0.295
ports = {28217: offline_timeout, 28218: deadline} if trial else {8215: deadline}
max_sessions = 16
interval = 0.020
selector = selectors.DefaultSelector()
totals = collections.Counter()
sessions = {}
delayed = []
ticket = itertools.count()
tag = secrets.token_bytes(8)


def udp():
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.setblocking(False)
    s.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 512 * 1024)
    s.setsockopt(socket.SOL_SOCKET, socket.SO_SNDBUF, 512 * 1024)
    return s


class Client:
    def __init__(self, listener, remote, t):
        self.listener = listener
        self.port = listener.getsockname()[1]
        self.key = (self.port, remote)
        self.deadline = ports[self.port]
        self.released = False
        self.remote = remote
        self.sock = udp()
        self.sock.connect(target)
        self.updated = self.token_time = t
        self.credits = 160
        self.rx = self.out = 0
        self.pending = collections.deque()
        self.due = 0
        self.queued = 0
        self.active = True
        selector.register(self.sock, selectors.EVENT_READ, self)

    def close(self):
        self.active = False
        selector.unregister(self.sock)
        self.sock.close()
        sessions.pop(self.key, None)

    def send(self, data):
        if not self.active:
            return
        try:
            self.listener.sendto(data, self.remote)
            totals["tx"] += 1
        except OSError:
            totals["txErrors"] += 1

    def emit(self, data, t, pace=False):
        if pace or self.queued or self.due > t:
            if len(delayed) >= 4096:
                # Drain the oldest ready batch first even under backpressure.
                drain_next()
                totals["paceLimit"] += 1
            due = max(t, self.due)
            self.due = min(t + 0.038, due + 0.00125)
            self.queued += 1
            heapq.heappush(delayed, (due, next(ticket), self, data))
        else:
            self.send(data)

    def receive(self, data, t):
        # Outside the monitoring window, forward immediately.
        self.out += 1
        if not last_ack or self.released:
            self.emit(data, t)
            return
        hold = t - ack_at > 0.043
        if len(self.pending) >= 192:
            self.flush(t, False)
            self.released = True
            self.emit(data, t)
            totals["overflow"] += 1
            return
        self.pending.append((t, data, hold))
        if not hold:
            self.emit(data, t)

    def flush(self, t, repair, ack=None):
        # Newer sequenced frames must never overtake a batch waiting for repair.
        cutoff = ack - 0.004 if ack is not None and not repair else t
        while self.pending and self.pending[0][0] <= cutoff:
            ts, data, held = self.pending.popleft()
            if held or (
                repair and ts >= last_ack - 0.004 and (ack is None or ts <= ack + 0.004)
            ):
                totals[str(self.port) + ("held" if held else "replayed")] += 1
                self.emit(data, t, True)


def drain_next():
    _, _, peer, data = heapq.heappop(delayed)
    peer.queued -= 1
    peer.send(data)


def ingress(listener):
    data, addr = listener.recvfrom(65535)
    if not 1 <= len(data) <= 1500 or not addr[1]:
        return
    key = (listener.getsockname()[1], addr)
    t = now()
    peer = sessions.get(key)
    if not peer:
        if len(sessions) >= max_sessions:
            totals["full"] += 1
            return
        peer = sessions[key] = Client(listener, addr, t)
    peer.credits = min(160, peer.credits + 600 * (t - peer.token_time))
    peer.token_time = t
    if peer.credits < 1:
        totals["rateLimited"] += 1
        return
    peer.credits -= 1
    peer.sock.send(data)
    peer.updated = t
    peer.rx += 1
    totals["in"] += 1


def ping_socket():
    if not reference:
        return None
    # Unprivileged Linux ping socket, direct forwarding if unavailable.
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_ICMP)
        s.setblocking(False)
        s.connect((reference, 0))
        selector.register(s, selectors.EVENT_READ, None)
        return s
    except OSError:
        print("No reference socket. Forwarding directly.")
        return None


def pulse(seq):
    b = struct.pack("!BBHHH", 8, 0, 0, 0, seq & 65535) + tag + struct.pack("!d", now())
    n = sum(struct.unpack("!12H", b))
    n = (n >> 16) + (n & 65535)
    check = (~(n + (n >> 16))) & 65535
    icmp.send(b[:2] + struct.pack("!H", check) + b[4:])
    totals["pulses"] += 1


def observe():
    global last_ack, ack_at
    b = icmp.recv(64)
    if len(b) != 24 or b[0] != 0 or b[8:16] != tag:
        return
    ack = struct.unpack("!d", b[16:])[0]
    t = now()
    if not last_ack < ack <= t or t - ack > 0.095:
        return
    gap = last_ack > 0 and ack - last_ack > 0.036
    if gap:
        totals["gaps"] += 1
    for peer in sessions.values():
        peer.flush(t, gap, ack)
        peer.released = False
    last_ack = ack
    ack_at = t


def timer(t):
    global last_ack
    if not last_ack:
        return
    for peer in sessions.values():
        if not peer.released and t >= last_ack + peer.deadline:
            peer.flush(t, peer.deadline < offline_timeout)
            peer.released = True
            totals[str(peer.port) + "expired"] += 1
    if t - last_ack >= offline_timeout:
        totals["offline"] += 1
        last_ack = 0


last_ack = ack_at = 0


def run():
    global icmp
    for port in ports:
        sock = udp()
        sock.bind((bind, port))
        selector.register(sock, selectors.EVENT_READ, "public")
    icmp = ping_socket()
    probe = clean = report = now()
    seq = 0
    print("Ready", list(ports), "reference", icmp is not None)
    while True:
        t = now()
        while delayed and delayed[0][0] <= t:
            drain_next()
        timer(t)
        if sessions and probe - t > interval:
            probe = t
        if t >= probe:
            if icmp and any(
                p.rx >= 3 and p.out and t - p.updated < 1.5 for p in sessions.values()
            ):
                try:
                    seq += 1
                    pulse(seq)
                except OSError:
                    totals["referenceErrors"] += 1
            probe = t + (interval if sessions or last_ack else 0.25)
        if t >= clean:
            for peer in list(sessions.values()):
                if t - peer.updated > (30 if peer.out else 4):
                    peer.close()
            clean = t + 1
        if t >= report:
            if sessions:
                print(
                    "sessions", len(sessions), "reference", bool(last_ack), dict(totals)
                )
            report = t + (10 if trial else 60)
        due = min(probe, delayed[0][0] if delayed else probe)
        if last_ack:
            for peer in sessions.values():
                if not peer.released:
                    due = min(due, last_ack + peer.deadline)
        for item, _ in selector.select(max(0, due - now())):
            try:
                if item.data == "public":
                    ingress(item.fileobj)
                elif item.data is None:
                    observe()
                else:
                    data = item.fileobj.recv(65535)
                    totals["out"] += 1
                    item.data.receive(data, now())
            except OSError:
                totals["socketErrors"] += 1


if __name__ == "__main__":
    run()
