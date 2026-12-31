"""Offline checks for the bounded queue, with no traffic to the VPS or clients."""

import struct
import unittest
from unittest.mock import Mock, patch

import relay as r


class RecoveryTest(unittest.TestCase):
    def setUp(self):
        r.totals.clear()
        r.sessions.clear()
        r.delayed.clear()
        r.last_ack = r.ack_at = 0
        self.log = []
        self.listener = Mock()
        self.listener.getsockname.return_value = ("127.0.0.1", next(iter(r.ports)))
        self.listener.sendto.side_effect = lambda b, addr: self.log.append(b)
        with (
            patch.object(r, "udp", return_value=Mock()),
            patch.object(r.selector, "register"),
        ):
            self.peer = r.Client(self.listener, ("127.0.0.1", 9999), 5)
        self.peer.deadline = r.deadline
        r.sessions[self.peer.key] = self.peer

    def ack(self, stamp, received, tag=r.tag):
        wire = bytes(8) + tag + struct.pack("!d", stamp)
        with (
            patch.object(r, "icmp", create=True) as s,
            patch.object(r, "now", return_value=received),
        ):
            s.recv.return_value = wire
            r.observe()

    def drain(self):
        while r.delayed:
            r.drain_next()

    def test_no_reference_forwards(self):
        self.peer.receive(b"direct", 10)
        self.assertEqual(self.log, [b"direct"])
        self.assertFalse(self.peer.pending)

    def test_healthy_stream_never_replays(self):
        self.ack(10, 10.030)
        self.peer.receive(b"normal", 10.031)
        self.ack(10.020, 10.050)
        self.ack(10.040, 10.070)
        self.drain()
        self.assertEqual(self.log, [b"normal"])
        self.assertFalse(self.peer.pending)

    def test_recover_in_order_then_resume(self):
        self.ack(10, 10.030)
        self.peer.receive(b"edge", 10.038)
        self.peer.receive(b"held", 10.092)
        self.assertEqual(self.log, [b"edge"])
        self.ack(10.161, 10.191)
        self.peer.receive(b"live", 10.192)
        self.drain()
        self.assertEqual(self.log, [b"edge", b"edge", b"held", b"live"])
        self.assertEqual(list(self.peer.pending), [(10.192, b"live", False)])
        self.ack(10.181, 10.211)
        self.ack(10.201, 10.231)
        self.assertFalse(self.peer.pending)

    def test_long_outage_releases_once(self):
        self.ack(10, 10.030)
        self.peer.receive(b"edge", 10.040)
        self.peer.receive(b"held", 10.100)
        r.timer(10.200)
        r.timer(10.201)
        self.drain()
        r.timer(10.300)
        self.peer.receive(b"offline", 10.301)
        self.drain()
        self.assertEqual(self.log, [b"edge", b"edge", b"held", b"offline"])
        self.assertEqual(r.last_ack, 0)

    def test_reject_wrong_late_and_stale_signals(self):
        self.ack(10, 10.030)
        self.ack(9.99, 10.031)
        self.ack(10.02, 10.05, b"bad-tag!")
        self.ack(10.04, 10.21)
        self.assertEqual((r.last_ack, r.ack_at), (10, 10.030))

    def test_bounded_cache_no_loss_of_held_data(self):
        self.ack(10, 10.030)
        for i in range(200):
            self.peer.receive(bytes([i]), 10.090)
        self.drain()
        self.assertEqual(b"".join(self.log), bytes(range(200)))
        self.assertFalse(self.peer.pending)
        self.assertEqual(r.totals["overflow"], 1)


if __name__ == "__main__":
    unittest.main()
