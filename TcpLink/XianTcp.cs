// RoR2 Windows helper. Local datagrams only; the destination is fixed by the server.
using System;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Diagnostics;
using System.IO;
using System.Threading;

internal static class XianTcp {
    const int LocalPort=18214, TcpPort=8214, MaxSize=4096;
    static readonly IPAddress Server=IPAddress.Parse(Environment.GetEnvironmentVariable("ROR2_SERVER_ADDRESS") ?? "127.0.0.1");
    static readonly Stopwatch clock=Stopwatch.StartNew();
    static volatile bool done;
    static volatile Exception readFailure;
    static volatile IPEndPoint player;
    static string pin;
    static UdpClient game;
    static TcpClient link;
    static SslStream tunnel;
    static long sent,received;
    static string ReadSetting(string name){
        string s=File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name)).Trim().ToUpperInvariant();
        if(s.Length!=64)throw new InvalidDataException("配置文件错误，请重新解压整个文件夹。");
        return s;
    }
    static bool Validate(object sender,X509Certificate cert,X509Chain chain,SslPolicyErrors err){
        if(cert==null)return false;
        using(var c=new X509Certificate2(cert))
        using(var sha=SHA256.Create()){
            DateTime now=DateTime.UtcNow;
            string hex=BitConverter.ToString(sha.ComputeHash(c.RawData)).Replace("-","");
            return hex==pin && c.NotBefore.ToUniversalTime()<=now && now<=c.NotAfter.ToUniversalTime();
        }
    }
    static void ReadAll(byte[] b,int count){
        int offset=0;
        while(offset<count) {
            int n=tunnel.Read(b,offset,count-offset);
            if(n<=0)throw new EndOfStreamException("服务器已断开。");
            offset+=n;
        }
    }
    static void ReceiveLoop(){
        byte[] b=new byte[MaxSize];
        try{
            while(!done){
                ReadAll(b,2);
                int n=b[0]*256+b[1];
                if(n==0)continue;
                if(n>MaxSize)throw new InvalidDataException("数据长度异常。");
                ReadAll(b,n);
                var endpoint=player;
                if(endpoint!=null){
                    game.Send(b,n,endpoint);
                    Interlocked.Increment(ref received);
                }
            }
        }catch(Exception ex){
            if(!done)readFailure=ex;
            done=true;
        }
    }
    static void Connect(){
        link=new TcpClient(AddressFamily.InterNetwork);
        link.NoDelay=true;
        IAsyncResult ar=link.BeginConnect(Server,TcpPort,null,null);
        if(!ar.AsyncWaitHandle.WaitOne(7000))throw new TimeoutException("连接超时。");
        link.EndConnect(ar);
        tunnel=new SslStream(link.GetStream(),false,Validate);
        tunnel.ReadTimeout=10000;
        tunnel.WriteTimeout=5000;
        tunnel.AuthenticateAsClient(Server.ToString(),null,SslProtocols.Tls12,false);
        string key=ReadSetting("tcp.key");
        byte[] hello=new byte[36];
        Array.Copy(System.Text.Encoding.ASCII.GetBytes("XT01"),hello,4);
        for(int i=0;i<32;i++)hello[i+4]=Convert.ToByte(key.Substring(2*i,2),16);
        tunnel.Write(hello);
        byte[] reply=new byte[2];
        ReadAll(reply,2);
        if(reply[0]!='O'||reply[1]!='K')throw new IOException("中转连接未获确认。");
        tunnel.ReadTimeout=25000;
    }
    static int Main(){
        try{
            Console.OutputEncoding=new System.Text.UTF8Encoding(false);
            Console.WriteLine("雨中冒险 2  |  游戏服 TCP 封装测试");
            pin=ReadSetting("cert.sha256");
            game=new UdpClient(new IPEndPoint(IPAddress.Loopback,LocalPort));
            game.Client.IOControl((IOControlCode)(-1744830452),new byte[]{0,0,0,0},null);
            game.Client.ReceiveBufferSize=524288;
            game.Client.ReceiveTimeout=600;
            Console.CancelKeyPress+=(sender,e)=>{e.Cancel=true;done=true;};
            Connect();
            Console.WriteLine("已连接游戏服 TCP 中转。请保持此窗口开启。游戏控制台使用");
            Console.WriteLine("connect \"127.0.0.1:"+LocalPort+"\"");
            Console.WriteLine("退出请按 Ctrl+C 或关闭窗口。");
            var reader=new Thread(ReceiveLoop);
            reader.IsBackground=true;
            reader.Start();
            long lastWrite=clock.ElapsedMilliseconds,lastPrint=lastWrite,lastGame=lastWrite;
            var frame=new byte[MaxSize+2];
            while(!done){
                IPEndPoint addr=null; byte[] data=null;
                try{ data=game.Receive(ref addr); }
                catch(SocketException e){ if(e.SocketErrorCode!=SocketError.TimedOut)throw; }
                long now=clock.ElapsedMilliseconds;
                if(data!=null && data.Length>0 && data.Length<=MaxSize && IPAddress.IsLoopback(addr.Address)){
                    if(player!=null && !player.Equals(addr) && now-lastGame<1500)continue;
                    player=addr;
                    lastGame=lastWrite=now;
                    frame[0]=(byte)(data.Length>>8);
                    frame[1]=(byte)data.Length;
                    Array.Copy(data,0,frame,2,data.Length);
                    tunnel.Write(frame,0,data.Length+2);
                    sent++;
                }
                if(now-lastWrite>=8000){
                    tunnel.Write(new byte[2]);
                    lastWrite=now;
                }
                if(now-lastPrint>=10000){
                    Console.WriteLine("TCP 已连接   发出 {0}   收到 {1}",sent,Interlocked.Read(ref received));
                    lastPrint=now;
                }
            }
            if(readFailure!=null)throw readFailure;
            return 0;
        }catch(Exception e){
            Console.Error.WriteLine("连接失败或已断开。"+e.GetBaseException().Message);
            Console.Error.WriteLine("请检查文件是否完整。重新运行后需要在游戏内重新连接。");
            if(!Console.IsInputRedirected)Thread.Sleep(6500);
            return 1;
        }finally{
            done=true;
            if(link!=null)link.Close();
            if(tunnel!=null)try{tunnel.Dispose();}catch(IOException){}
            if(game!=null)game.Close();
        }
    }
}
