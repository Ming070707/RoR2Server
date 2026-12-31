// Windows .NET Framework 4.x. Accept datagrams only from a local game instance.
using System;
using System.IO;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Threading;

internal static class XianLink {
    const int Block=1240;
    const int LocalPort=18212;
    static readonly IPEndPoint Server=new IPEndPoint(IPAddress.Parse(Environment.GetEnvironmentVariable("ROR2_SERVER_ADDRESS") ?? "127.0.0.1"),8213);
    static readonly Stopwatch Clock=Stopwatch.StartNew();
    static UdpClient local,net;
    static HMACSHA256 mac;
    static IPEndPoint player;
    static ulong nonce,session;
    static uint outgoing,expected=1,hello;
    static long lastHello=-100000,lastConfirmed=-100000,lastClient=-100000,lastStats;
    static long incoming,duplicates,skipped;
    static bool quitting;
    class Chunk {
        internal byte[][] parts;
        internal int have;
        internal long time;
        internal Chunk(int n,long t) {parts=new byte[n][];time=t;}
        internal bool Ready {get {return have==parts.Length;}}
        internal byte[] Payload() {
            if(parts.Length==1)return parts[0];
            byte[] d=new byte[parts[0].Length+parts[1].Length];
            Array.Copy(parts[0],d,parts[0].Length);
            Array.Copy(parts[1],0,d,parts[0].Length,parts[1].Length);
            return d;
        }
    }
    static readonly Dictionary<uint,Chunk> pending=new Dictionary<uint,Chunk>();
    static void Send(char kind,ulong id,uint seq,byte[] p,int at,int len,int idx,int count) {
        byte[] d=new byte[len+32];
        d[0]=(byte)kind; d[1]=1; d[2]=(byte)idx; d[3]=(byte)count;
        Array.Copy(BitConverter.GetBytes(id),0,d,4,8);
        Array.Copy(BitConverter.GetBytes(seq),0,d,12,4);
        if(len>0)Array.Copy(p,at,d,16,len);
        Array.Copy(mac.ComputeHash(d,0,len+16),0,d,len+16,16);
        net.Send(d,d.Length);
    }
    static void ReadNetwork(long now) {
        IPEndPoint origin=null;
        byte[] d=net.Receive(ref origin);
        if(d.Length<32 || d.Length>Block+32 || d[1]!=1)return;
        int l=d.Length-16;
        byte[] tag=mac.ComputeHash(d,0,l);
        int mismatch=0;
        for(int i=0;i<16;i++)mismatch |=tag[i]^d[l+i];
        if(mismatch!=0)return;
        ulong token=BitConverter.ToUInt64(d,4);
        uint seq=BitConverter.ToUInt32(d,12);
        if(d[0]=='C' && d.Length==40 && token==nonce && seq==hello) {
            ulong next=BitConverter.ToUInt64(d,16);
            if(next!=session) {
                session=next; expected=1; pending.Clear(); outgoing=0;
                Console.WriteLine("已连接游戏服中转。保持此窗口开启，游戏控制台使用");
                Console.WriteLine("connect \"127.0.0.1:"+LocalPort+"\"");
            }
            lastConfirmed=now;
            return;
        }
        int idx=d[2],n=d[3];
        if(d[0]!='D' || session==0 || token!=session || n<1 || n>2 || idx>=n || l==16)return;
        lastConfirmed=now;
        Send('A',session,seq,null,0,0,idx,n);
        if(seq<expected) {duplicates++;return;}
        Chunk c;
        if(!pending.TryGetValue(seq,out c)) { c=new Chunk(n,now);pending.Add(seq,c); }
        if(c.parts.Length!=n || c.parts[idx]!=null){duplicates++;return;}
        byte[] data=new byte[l-16];
        Array.Copy(d,16,data,0,data.Length);
        c.parts[idx]=data; c.have++;
    }
    static void Forward(long now) {
        while(pending.Count>0) {
            Chunk c;
            if(pending.TryGetValue(expected,out c) && c.Ready) {
                var data=c.Payload();
                if(player!=null) {local.Send(data,data.Length,player); incoming++;}
                pending.Remove(expected); expected++;
                continue;
            }
            uint low=uint.MaxValue; long oldest=now;
            foreach(var kv in pending) {low=Math.Min(low,kv.Key);oldest=Math.Min(oldest,kv.Value.time);}
            if(now-oldest<100 && pending.Count<128)return;
            if(low>expected){skipped+=low-expected;expected=low;}
            else {pending.Remove(expected);skipped++;expected++;}
        }
    }
    static void ReadLocal(long now) {
        IPEndPoint p=null;
        byte[] d=local.Receive(ref p);
        if(!IPAddress.IsLoopback(p.Address) || session==0 || d.Length==0 || d.Length>Block*2)return;
        if(player!=null && !player.Equals(p) && now-lastClient<1500)return;
        player=p; lastClient=now;
        int count=(d.Length+Block-1)/Block;
        outgoing++;
        for(int i=0;i<count;i++) Send('U',session,outgoing,d,i*Block,Math.Min(Block,d.Length-i*Block),i,count);
    }
    static int Main() {
        try {
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            Console.WriteLine("雨中冒险 2  |  游戏服 UDP 补发助手");
            string key=File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"link.key")).Trim();
            if(key.Length!=64)throw new IOException("请将 link.key 与程序放在同一文件夹。");
            byte[] raw=new byte[32];
            for(int i=0;i<32;i++)raw[i]=Convert.ToByte(key.Substring(2*i,2),16);
            mac=new HMACSHA256(raw);
            byte[] rnd=new byte[8];
            using(var rng=RandomNumberGenerator.Create())rng.GetBytes(rnd);
            nonce=BitConverter.ToUInt64(rnd,0);
            local=new UdpClient(new IPEndPoint(IPAddress.Loopback,LocalPort));
            net=new UdpClient(AddressFamily.InterNetwork);
            net.Connect(Server);
            foreach(UdpClient sk in new[]{net,local}){
                sk.Client.ReceiveBufferSize=524288;
                sk.Client.IOControl((IOControlCode)(-1744830452),new byte[]{0,0,0,0},null);
            }
            Console.CancelKeyPress+=(sender,e)=>{e.Cancel=true;quitting=true;};
            Console.WriteLine("正在检查连接。退出请按 Ctrl+C 或关闭窗口。");
            var list=new List<Socket>();
            while(!quitting) {
                long now=Clock.ElapsedMilliseconds;
                if(now-lastHello>=(now-lastConfirmed>12000?300:8000)) {
                    Send('H',nonce,++hello,new byte[8],0,8,0,1);
                    lastHello=now;
                }
                if(now-lastStats>=10000){
                    lastStats=now;
                    if(session==0 || now-lastConfirmed>12000)Console.WriteLine("暂未收到回复，自动重试中…");
                    else Console.WriteLine("已连接  发出 {0}  收到 {1}  去重 {2}  跳过 {3}",outgoing,incoming,duplicates,skipped);
                }
                list.Clear(); list.Add(net.Client);list.Add(local.Client);
                Socket.Select(list,null,null,pending.Count==0?100000:3000);
                now=Clock.ElapsedMilliseconds;
                if(list.Contains(net.Client))ReadNetwork(now);
                if(list.Contains(local.Client))ReadLocal(now);
                Forward(now);
            }
            return 0;
        }catch(Exception ex){
            Console.Error.WriteLine("启动或运行失败。"+ex.Message);
            if(!Console.IsInputRedirected)Thread.Sleep(6000);
            return 1;
        }finally{
            if(net!=null)net.Close();
            if(local!=null)local.Close();
            if(mac!=null)mac.Dispose();
        }
    }
}
