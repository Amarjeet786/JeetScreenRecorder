using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using JeetScreenRecorder.Utils;

namespace JeetScreenRecorder.Audio;

/// <summary>
/// Embedded HTTPS + RFC 6455 WebSocket server on port 8766 that lets any mobile phone on the same Wi-Fi
/// stream raw 48 kHz Int16 PCM microphone audio directly into AudioMixerEngine.
/// </summary>
public sealed class PhoneMicServer : IDisposable
{
    public const int Port = 8766;
    private const string WsMagic = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private TcpListener? _listener;
    private X509Certificate2? _cert;
    private CancellationTokenSource? _cts;

    public bool IsRunning { get; private set; }
    public bool PhoneConnected { get; private set; }
    public string MobileUrl => $"https://{GetPrimaryLanIp()}:{Port}/mobile";

    public event Action<byte[]>? PcmReceived;
    public event Action<bool>? ConnectionChanged;

    public void Start()
    {
        if (IsRunning) return;
        try
        {
            _cert ??= CreateSelfSignedCert();
            _cts = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Any, Port);
            _listener.Start();
            IsRunning = true;
            _ = AcceptLoopAsync(_cts.Token);
            AppLogger.Info($"PhoneMicServer started on {MobileUrl}");
        }
        catch (Exception ex)
        {
            AppLogger.Error("PhoneMicServer failed to start", ex);
        }
    }

    public void Stop()
    {
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        SetPhoneConnected(false);
    }

    private void SetPhoneConnected(bool connected)
    {
        if (PhoneConnected == connected) return;
        PhoneConnected = connected;
        ConnectionChanged?.Invoke(connected);
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var client = await _listener.AcceptTcpClientAsync(ct);
                client.NoDelay = true;
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private async Task HandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        using var _ = tcp;
        try
        {
            using var ssl = new SslStream(tcp.GetStream(), false);
            await ssl.AuthenticateAsServerAsync(_cert!, false, System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13, false);

            var reqText = await ReadHttpHeaderAsync(ssl, ct);
            if (string.IsNullOrEmpty(reqText)) return;

            var lines = reqText.Split("\r\n");
            var firstLine = lines[0].Split(' ');
            var path = firstLine.Length > 1 ? firstLine[1].Split('?')[0] : "/";

            string? wsKey = null;
            foreach (var line in lines)
            {
                if (line.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))
                    wsKey = line.Substring("Sec-WebSocket-Key:".Length).Trim();
            }

            if (!string.IsNullOrEmpty(wsKey))
            {
                var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + WsMagic)));
                var resp = $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n";
                await ssl.WriteAsync(Encoding.ASCII.GetBytes(resp), ct);
                await HandleWebSocketAsync(ssl, ct);
                return;
            }

            if (path == "/mobile-worklet.js")
            {
                await SendHttpAsync(ssl, 200, "application/javascript; charset=utf-8", MobileWorkletJs, ct);
            }
            else
            {
                await SendHttpAsync(ssl, 200, "text/html; charset=utf-8", MobileHtml, ct);
            }
        }
        catch { }
    }

    private async Task HandleWebSocketAsync(SslStream stream, CancellationToken ct)
    {
        SetPhoneConnected(true);
        AppLogger.Info("PhoneMic connected over Wi-Fi");
        try
        {
            var hdr = new byte[2];
            while (!ct.IsCancellationRequested)
            {
                if (!await ReadExactAsync(stream, hdr, 2, ct)) break;
                int opcode = hdr[0] & 0x0F;
                bool masked = (hdr[1] & 0x80) != 0;
                long len = hdr[1] & 0x7F;

                if (len == 126)
                {
                    var b = new byte[2];
                    if (!await ReadExactAsync(stream, b, 2, ct)) break;
                    len = (b[0] << 8) | b[1];
                }
                else if (len == 127)
                {
                    var b = new byte[8];
                    if (!await ReadExactAsync(stream, b, 8, ct)) break;
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | b[i];
                }

                if (len > 1_048_576) break;

                byte[]? mask = null;
                if (masked)
                {
                    mask = new byte[4];
                    if (!await ReadExactAsync(stream, mask, 4, ct)) break;
                }

                var payload = new byte[len];
                if (len > 0 && !await ReadExactAsync(stream, payload, (int)len, ct)) break;

                if (masked && mask != null)
                {
                    for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];
                }

                if (opcode == 0x08) break; // close
                if (opcode == 0x09) // ping -> pong
                {
                    await SendWsFrameAsync(stream, 0x0A, payload, ct);
                    continue;
                }
                if (opcode == 0x02) // binary PCM Int16
                {
                    PcmReceived?.Invoke(payload);
                }
                else if (opcode == 0x01) // text ping/hello
                {
                    var txt = Encoding.UTF8.GetString(payload);
                    if (txt.Contains("\"ping\""))
                    {
                        var pong = txt.Replace("\"ping\"", "\"pong\"");
                        await SendWsFrameAsync(stream, 0x01, Encoding.UTF8.GetBytes(pong), ct);
                    }
                }
            }
        }
        finally
        {
            SetPhoneConnected(false);
            AppLogger.Info("PhoneMic disconnected");
        }
    }

    private static async Task SendWsFrameAsync(Stream s, int opcode, byte[] data, CancellationToken ct)
    {
        var hdr = data.Length < 126
            ? new byte[] { (byte)(0x80 | opcode), (byte)data.Length }
            : new byte[] { (byte)(0x80 | opcode), 126, (byte)(data.Length >> 8), (byte)(data.Length & 0xFF) };
        await s.WriteAsync(hdr, ct);
        if (data.Length > 0) await s.WriteAsync(data, ct);
    }

    private static async Task<string> ReadHttpHeaderAsync(Stream s, CancellationToken ct)
    {
        var buf = new byte[4096];
        int total = 0;
        while (total < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(total, buf.Length - total), ct);
            if (n <= 0) break;
            total += n;
            var str = Encoding.ASCII.GetString(buf, 0, total);
            if (str.Contains("\r\n\r\n")) return str;
        }
        return "";
    }

    private static async Task<bool> ReadExactAsync(Stream s, byte[] buf, int count, CancellationToken ct)
    {
        int off = 0;
        while (off < count)
        {
            int n = await s.ReadAsync(buf.AsMemory(off, count - off), ct);
            if (n <= 0) return false;
            off += n;
        }
        return true;
    }

    private static async Task SendHttpAsync(Stream s, int code, string contentType, string body, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var hdr = $"HTTP/1.1 {code} OK\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes(hdr), ct);
        await s.WriteAsync(bytes, ct);
    }

    public static string GetPrimaryLanIp()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var desc = ni.Description.ToLowerInvariant();
                if (desc.Contains("virtual") || desc.Contains("vmware") || desc.Contains("wsl")) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch { }
        return "127.0.0.1";
    }

    private static X509Certificate2 CreateSelfSignedCert()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=JS Recorder Local", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        if (IPAddress.TryParse(GetPrimaryLanIp(), out var lanIp)) san.AddIpAddress(lanIp);
        req.CertificateExtensions.Add(san.Build());
        var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
        return new X509Certificate2(cert.Export(X509ContentType.Pfx));
    }

    public void Dispose() => Stop();

    private const string MobileWorkletJs = @"class MicCaptureProcessor extends AudioWorkletProcessor {
  constructor() {
    super();
    this.chunkSize = 1024;
    this.buffer = new Int16Array(this.chunkSize);
    this.offset = 0;
    this.gain = 1.0;
    this.muted = false;
    this.port.onmessage = (e) => {
      if (typeof e.data.gain === 'number') this.gain = e.data.gain;
      if (typeof e.data.muted === 'boolean') this.muted = e.data.muted;
    };
  }
  process(inputs) {
    const input = inputs[0];
    if (!input || !input[0]) return true;
    const ch = input[0];
    let sumSq = 0;
    for (let i = 0; i < ch.length; i++) {
      let s = this.muted ? 0 : ch[i] * this.gain;
      if (s > 1) s = 1; else if (s < -1) s = -1;
      sumSq += s * s;
      this.buffer[this.offset++] = s < 0 ? s * 0x8000 : s * 0x7fff;
      if (this.offset >= this.chunkSize) {
        const out = this.buffer.slice(0);
        this.port.postMessage({ pcm: out.buffer, rms: Math.sqrt(sumSq / ch.length) }, [out.buffer]);
        this.offset = 0;
      }
    }
    return true;
  }
}
registerProcessor('mic-capture-processor', MicCaptureProcessor);";

    private const string MobileHtml = @"<!DOCTYPE html><html><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>
<title>JS Recorder — Mobile Mic</title>
<style>body{font-family:system-ui,sans-serif;background:#0a1020;color:#eef2ff;padding:20px;max-width:420px;margin:auto;text-align:center}
.card{background:#111b33;border:1px solid #25345c;border-radius:14px;padding:16px;margin-top:14px}
button{width:100%;padding:15px;border:none;border-radius:12px;font-size:16px;font-weight:700;cursor:pointer;background:#38bdf8;color:#08101e}
button.stop{background:#ef4444;color:#fff}.bar{height:14px;background:#070b16;border-radius:99px;overflow:hidden;margin:12px 0}
.fill{height:100%;width:0%;background:linear-gradient(90deg,#22c55e,#eab308,#ef4444);transition:width 50ms}</style></head>
<body><h2>🎙️ JS Recorder — Phone Mic</h2><p style='color:#94a3b8;font-size:13px'>48 kHz Wi-Fi Studio Microphone</p>
<div class='card'><div id='st'>Disconnected</div><div class='bar'><div id='fl' class='fill'></div></div>
<button id='btn'>Start Mic Stream • माइक चालू करें</button></div>
<div class='card' style='text-align:left;font-size:14px'><label>Gain: <span id='gl'>1.0x</span><input id='gs' type='range' min='0.5' max='3' step='0.1' value='1' style='width:100%'></label>
<label style='display:flex;justify-content:space-between;margin-top:10px'><span>Raw Studio Mic Quality</span><input id='raw' type='checkbox' checked></label></div>
<script>
let ws,ctx,node,stream,run=false;const btn=document.getElementById('btn'),st=document.getElementById('st'),fl=document.getElementById('fl'),gs=document.getElementById('gs'),gl=document.getElementById('gl'),raw=document.getElementById('raw');
gs.oninput=()=>{gl.textContent=parseFloat(gs.value).toFixed(1)+'x';if(node)node.port.postMessage({gain:parseFloat(gs.value)})};
btn.onclick=async()=>{
  if(run){run=false;if(ws)ws.close();if(stream)stream.getTracks().forEach(t=>t.stop());if(ctx)ctx.close();btn.textContent='Start Mic Stream • माइक चालू करें';btn.className='';st.textContent='Disconnected';fl.style.width='0%';return;}
  stream=await navigator.mediaDevices.getUserMedia({audio:{sampleRate:{ideal:48000},channelCount:1,echoCancellation:!raw.checked,noiseSuppression:!raw.checked,autoGainControl:!raw.checked}});
  ctx=new (window.AudioContext||window.webkitAudioContext)({sampleRate:48000,latencyHint:'interactive'});
  await ctx.audioWorklet.addModule('/mobile-worklet.js');
  node=new AudioWorkletNode(ctx,'mic-capture-processor');
  node.port.onmessage=e=>{fl.style.width=Math.min(100,Math.round(e.data.rms*320))+'%';if(ws&&ws.readyState===1)ws.send(e.data.pcm);};
  ctx.createMediaStreamSource(stream).connect(node);
  ws=new WebSocket('wss://'+location.host+'/ws');ws.binaryType='arraybuffer';
  ws.onopen=()=>{st.textContent='Streaming to JS Recorder PC';};ws.onclose=()=>{if(run)st.textContent='Disconnected';};
  run=true;btn.textContent='Stop Mic Stream • बंद करें';btn.className='stop';
};
</script></body></html>";
}
