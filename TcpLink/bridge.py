"""Length-framed RoR2 datagrams, one TLS/TCP stream per local player."""
import asyncio as aio
from collections import Counter
import hmac
import os
from pathlib import Path
import socket
import ssl
import struct

BIND = (os.getenv("ROR2_BIND", "127.0.0.1"), 8214)
TARGET = (BIND[0], int(os.getenv("ROR2_GAME_PORT", "27015")))
CRED = Path(os.environ["CREDENTIALS_DIRECTORY"])
ACCESS = bytes.fromhex((CRED / "tcp.key").read_text().strip())
if len(ACCESS) != 32:
    raise ValueError("Invalid access key")
FRAME = struct.Struct("!H")
MAX_LEN = 4096
clients = set()
totals = Counter()

async def drain(writer):
    if writer.transport.get_write_buffer_size() >= 32768:
        await aio.wait_for(writer.drain(), 3)

async def client_to_game(reader, writer, udp):
    loop = aio.get_running_loop()
    epoch = loop.time()
    budget = 600
    while True:
        size, = FRAME.unpack(await aio.wait_for(reader.readexactly(2), 38))
        if size > MAX_LEN:
            raise ValueError("frame too large")
        now = loop.time()
        if now-epoch >= 1:
            epoch, budget = now, 600
        budget -= 1
        if budget < 0:
            raise ValueError("rate limit")
        if not size: # heartbeat only, never sent to the game
            writer.write(b"\0\0")
            await drain(writer)
            continue
        payload = await aio.wait_for(reader.readexactly(size), 5)
        await loop.sock_sendall(udp, payload)
        totals['to_game'] += 1

async def game_to_client(udp, writer):
    loop = aio.get_running_loop()
    while True:
        pkt = await loop.sock_recv(udp, MAX_LEN + 1)
        if not 0 < len(pkt) <= MAX_LEN:
            totals['oversized'] += 1
            continue
        writer.write(FRAME.pack(len(pkt)) + pkt)
        await drain(writer)
        totals['to_client'] += 1

async def handle(reader, writer):
    tasks = []
    udp = None
    try:
        if len(clients) >= 16:
            return
        clients.add(writer)
        sk = writer.get_extra_info("socket")
        sk.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        writer.transport.set_write_buffer_limits(high=32768, low=8192)
        key = await aio.wait_for(reader.readexactly(36), 6)
        if not hmac.compare_digest(key, b"XT01" + ACCESS):
            totals["denied"] += 1
            return
        udp = socket.socket(socket.AF_INET,socket.SOCK_DGRAM)
        udp.setblocking(False)
        udp.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 524288)
        udp.connect(TARGET)
        writer.write(b"OK")
        await writer.drain()
        totals["joined"] += 1
        tasks = [aio.create_task(client_to_game(reader,writer,udp)),
                 aio.create_task(game_to_client(udp,writer))]
        done, _ = await aio.wait(tasks, return_when=aio.FIRST_COMPLETED)
        for task in done:
            task.result()
    except (aio.IncompleteReadError, ConnectionError):
        pass
    except (OSError, aio.TimeoutError, ValueError):
        totals["errors"] += 1
    finally:
        for task in tasks:
            task.cancel()
        if tasks:
            await aio.gather(*tasks,return_exceptions=True)
        if udp:
            udp.close()
        clients.discard(writer)
        writer.close()
        try:
            await aio.wait_for(writer.wait_closed(),1)
        except (OSError, aio.TimeoutError):
            writer.transport.abort()

async def main():
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
    ctx.minimum_version = ssl.TLSVersion.TLSv1_2
    ctx.load_cert_chain(str(Path(__file__).with_name("tls.crt")), str(CRED / "tls.key"))
    srv = await aio.start_server(handle,*BIND,ssl=ctx,ssl_handshake_timeout=6,backlog=32,limit=32768)
    print('RoR2 TCP listening',BIND[1], 'fixed game port',TARGET[1],flush=True)
    async with srv:
        while True:
            await aio.sleep(30)
            if totals:
                print('30s',len(clients),dict(totals),flush=True)
                totals.clear()

if __name__ == "__main__":
    aio.run(main())
