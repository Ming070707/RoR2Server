"""Fixed destination RoR2 UDP recovery link. Never accepts a destination from a client."""
import collections
import hashlib
import heapq
import hmac
import os
from pathlib import Path
import secrets
import selectors
import socket
import struct
import time

HOST=os.getenv("ROR2_BIND", "127.0.0.1")
PORT=8213
TARGET=(HOST,int(os.getenv("ROR2_GAME_PORT", "27015")))
KEY=bytes.fromhex((Path(os.environ["CREDENTIALS_DIRECTORY"])/"link.key").read_text().strip())
if len(KEY)!=32: raise ValueError("Invalid key length")
HEAD=struct.Struct("<cBBBQI")
UNIT=1240
MAXSESS=12
DELAYS=(.042,.083,.124,.165,.206,.265,.35,.46)
M=time.monotonic

def tag(data):
    return hmac.new(KEY,data,hashlib.sha256).digest()[:16]

def frame(kind, token, seq, payload=b"", idx=0, count=1):
    data=HEAD.pack(kind,1,idx,count,token,seq)+payload
    return data+tag(data)

def udp():
    sk=socket.socket(socket.AF_INET,socket.SOCK_DGRAM)
    sk.setblocking(False)
    sk.setsockopt(socket.SOL_SOCKET,socket.SO_RCVBUF,524288)
    return sk

class Peer:
    def __init__(self,nonce,now):
        self.nonce=nonce
        self.token=secrets.randbits(64) or 1
        self.sock=None
        self.last=self.since=now
        self.next=0
        self.blocks={}
        self.seen=set()
        self.high=0
        self.wait={}
        self.budget=512

def serve():
    public=udp()
    public.bind((HOST,PORT))
    selector=selectors.DefaultSelector()
    selector.register(public,selectors.EVENT_READ,None)
    peers={}
    timers=[]
    counts=collections.Counter()
    def close(addr):
        peer=peers.pop(addr)
        if peer.sock:
            selector.unregister(peer.sock)
            peer.sock.close()
    def send(packet,addr):
        try: public.sendto(packet,addr)
        except OSError: counts["send_error"]+=1
    def receive(addr,packet,now):
        if not 32<=len(packet)<=UNIT+32 or not hmac.compare_digest(tag(packet[:-16]),packet[-16:]):return
        kind,ver,idx,num,token,seq=HEAD.unpack_from(packet)
        data=packet[16:-16]
        if ver!=1 or not 0<=idx<num<=2:return
        peer=peers.get(addr)
        if kind==b'H' and len(data)==8 and idx==0:
            if peer is None:
                if len(peers)>=MAXSESS:return
                peer=peers[addr]=Peer(token,now)
            if peer.nonce!=token:
                if now-peer.last<2:return
                close(addr)
                peer=peers[addr]=Peer(token,now)
            if now-peer.since>=1: peer.since=now; peer.budget=512
            peer.budget-=1
            if peer.budget<0:return
            send(frame(b'C',token,seq,struct.pack('<Q',peer.token)),addr)
            peer.last=now
            return
        if peer is None or token!=peer.token:return
        if kind==b'A' and not data:
            if peer.wait.pop((seq,idx),None) is not None:counts['acked']+=1
            return
        if kind!=b'U' or not data or not seq or seq+256<=peer.high or seq in peer.seen:return
        if now-peer.since>=1: peer.since=now; peer.budget=512
        peer.budget-=1
        if peer.budget<0:return
        peer.last=now
        if num==2:
            if seq not in peer.blocks and len(peer.blocks)>=64:return
            parts=peer.blocks.setdefault(seq,[now,None,None])
            parts[idx+1]=data
            if parts[1] is None or parts[2] is None:return
            data=parts[1]+parts[2]
            del peer.blocks[seq]
        peer.high=max(peer.high,seq)
        peer.seen.add(seq)
        if len(peer.seen)>512:peer.seen={x for x in peer.seen if x+256>peer.high}
        if not peer.sock:
            peer.sock=udp()
            peer.sock.connect(TARGET)
            selector.register(peer.sock,selectors.EVENT_READ,addr)
        try:
            peer.sock.send(data)
            counts['up']+=1
        except OSError:counts['game_error']+=1
    def downstream(peer,addr,packet,now):
        if not 0<len(packet)<=2*UNIT or len(peer.wait)>=512:
            counts['overflow']+=1
            return
        peer.next+=1
        seq=peer.next
        counts['down']+=1
        num=(len(packet)+UNIT-1)//UNIT
        for idx in range(num):
            value=frame(b'D',peer.token,seq,packet[idx*UNIT:(idx+1)*UNIT],idx,num)
            send(value,addr)
            peer.wait[seq,idx]=value
            heapq.heappush(timers,(now+DELAYS[0],addr,peer.token,seq,idx,now,0))
    sweep=M()+1
    summary=M()+30
    print("RoR2 recovery link ready on UDP",PORT,flush=True)
    while True:
        timeout=min(sweep,timers[0][0] if timers else sweep)-M()
        for item,_ in selector.select(max(0,timeout)):
            sk=item.fileobj
            if sk.fileno()==-1:continue
            for k in range(48):
                try: payload,addr=sk.recvfrom(4096)
                except BlockingIOError:break
                except OSError:
                    counts["socket_error"]+=1
                    break
                now=M()
                if sk is public: receive(addr,payload,now)
                elif item.data in peers: downstream(peers[item.data],item.data,payload,now)
        now=M()
        while timers and timers[0][0]<=now:
            due,addr,token,seq,idx,base,j=heapq.heappop(timers)
            peer=peers.get(addr)
            if not peer or token!=peer.token:continue
            pkt=peer.wait.get((seq,idx))
            if pkt is None:continue
            if j==len(DELAYS) or now-base>.57:
                del peer.wait[seq,idx]
                counts['unconfirmed']+=1
                continue
            send(pkt,addr)
            counts['retry']+=1
            j+=1
            delay=DELAYS[j] if j<len(DELAYS) else .58
            heapq.heappush(timers,(base+delay,addr,token,seq,idx,base,j))
        if now>=sweep:
            sweep=now+1
            for addr,peer in list(peers.items()):
                if now-peer.last>45:close(addr)
                else:
                    for seq,v in list(peer.blocks.items()):
                        if now-v[0]>.8: del peer.blocks[seq]
        if now>=summary:
            summary=now+30
            if counts:print('30s',dict(counts),flush=True)
            counts.clear()
if __name__=='__main__': serve()
