using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using UnityEngine;

/// <summary>
/// KineverseBridge: Cầu nối thời gian thực giữa AI Core (WebGL JS hoặc Python/Rust WebSocket) và Unity Scene.
/// Thực thi đặc tả kineverse-interaction/1.0 (INTEGRATION_CONTRACT.md).
/// Tự khởi tạo nếu scene chưa gắn sẵn, và hỗ trợ:
/// 1. WebGL: JS gọi unityInstance.SendMessage("KineverseBridge", "OnWebCommand", json)
/// 2. Editor / Standalone: WebSocket Server RFC 6455 trên ws://127.0.0.1:8766/interaction
/// </summary>
public class KineverseBridge : MonoBehaviour
{
    public static KineverseBridge Instance { get; private set; }

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")]
    private static extern void Kineverse_OnUnityReady();

    [DllImport("__Internal")]
    private static extern void Kineverse_OnStateUpdate(string json);
#endif

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void EnsureInstance()
    {
        if (Instance != null) return;
        if (FindFirstObjectByType<KineverseBridge>() != null) return;
        var go = new GameObject("KineverseBridge");
        go.AddComponent<KineverseBridge>();
    }

    [Header("References")]
    public PlayerInteractor playerInteractor;
    public PlayerController playerController;

    [Header("WebSocket Settings (Editor / Standalone)")]
    public int listenPort = 8766;
    public bool autoStartServer = true;

    [Header("AI Sensitivity")]
    public float swipeLookDegrees = 18f;
    public float scaleStepFactor = 0.08f;

    private readonly ConcurrentQueue<string> _rawQueue = new ConcurrentQueue<string>();

    [Serializable]
    public class PositionData
    {
        public float x;
        public float y;
        public float z;
    }

    [Serializable]
    public class InteractionPayload
    {
        public float dx;
        public float dy;
        public float delta;
        public string hand;
        public string gesture;
        public string reason;
        public PositionData position;
    }

    [Serializable]
    public class InteractionMessage
    {
        public string type;
        public string message_id;
        public string source;
        public string command;
        public string mode;
        public string module;
        public double timestamp;
        public InteractionPayload payload;
    }

    void Awake()
    {
        if (Instance == null) Instance = this;
        else { Destroy(gameObject); return; }

        ResolveRefs();
    }

    void Start()
    {
        ResolveRefs();
#if !UNITY_WEBGL || UNITY_EDITOR
        if (autoStartServer) StartWsServer();
#else
        try { Kineverse_OnUnityReady(); } catch { }
#endif
    }

    void ResolveRefs()
    {
        if (playerInteractor == null) playerInteractor = FindFirstObjectByType<PlayerInteractor>();
        if (playerController == null) playerController = FindFirstObjectByType<PlayerController>();
    }

    void Update()
    {
        if (playerInteractor == null || playerController == null) ResolveRefs();
        while (_rawQueue.TryDequeue(out var json))
        {
            ProcessJson(json);
        }
    }

    /// <summary>Điểm vào từ WebGL JavaScript hoặc WebSocket thread.</summary>
    public void OnWebCommand(string jsonMessage)
    {
        if (!string.IsNullOrEmpty(jsonMessage))
            _rawQueue.Enqueue(jsonMessage);
    }

    /// <summary>Shortcut từ JS để chuyển nhanh nguồn: "mouse" | "camera" | "glove".</summary>
    public void OnWebControlMode(string source)
    {
        if (playerInteractor == null) ResolveRefs();
        if (playerInteractor == null) return;
        bool isHand = source == "camera" || source == "glove";
        playerInteractor.SetControlMode(isHand
            ? PlayerInteractor.ControlSourceMode.HandPointer
            : PlayerInteractor.ControlSourceMode.MouseKeyboard);
        NotifyWebState("mode_changed", source);
    }

    /// <summary>Shortcut nhẹ từ JS để cập nhật tọa độ con trỏ tay mỗi frame.</summary>
    public void OnWebPointer(string xy)
    {
        if (string.IsNullOrEmpty(xy)) return;
        if (playerInteractor == null) ResolveRefs();
        if (playerInteractor == null || playerInteractor.ControlMode != PlayerInteractor.ControlSourceMode.HandPointer) return;
        int comma = xy.IndexOf(',');
        if (comma <= 0 || comma >= xy.Length - 1) return;
        if (float.TryParse(xy.Substring(0, comma), NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
            float.TryParse(xy.Substring(comma + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out float y))
        {
            playerInteractor.SetAiPointer(new Vector2(x, y));
        }
    }

    /// <summary>Được JS gọi khi trình duyệt thoát Pointer Lock (bấm Esc lần đầu trong WebGL).</summary>
    public void OnWebPointerLockLost(string _)
    {
        if (HUD.Instance != null)
            HUD.Instance.PauseFromPointerLockLost();
    }

    private void ProcessJson(string jsonMessage)
    {
        InteractionMessage msg;
        try
        {
            msg = JsonUtility.FromJson<InteractionMessage>(jsonMessage);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[KineverseBridge] JSON parse error: " + ex.Message);
            return;
        }
        if (msg == null) return;

        if (msg.type == "set_control_mode")
        {
            OnWebControlMode(msg.source ?? msg.mode ?? "mouse");
            return;
        }

        if (msg.type == "load_module" && !string.IsNullOrEmpty(msg.module))
        {
            var loader = FindFirstObjectByType<ProgressiveModelLoader>();
            if (loader != null) loader.LoadModuleById(msg.module);
            return;
        }

        if (msg.type == "interaction")
        {
            ExecuteCommand(msg);
        }
    }

    private void ExecuteCommand(InteractionMessage msg)
    {
        if (playerInteractor == null) return;

        // Tự động kích hoạt chế độ HandPointer nếu nhận lệnh từ camera hoặc glove
        if (msg.source == "camera" || msg.source == "glove")
        {
            if (playerInteractor.ControlMode != PlayerInteractor.ControlSourceMode.HandPointer)
                playerInteractor.SetControlMode(PlayerInteractor.ControlSourceMode.HandPointer);
        }
        else if (msg.source == "mouse" && msg.command == "RESET_MODE")
        {
            playerInteractor.SetControlMode(PlayerInteractor.ControlSourceMode.MouseKeyboard);
            return;
        }

        var p = msg.payload ?? new InteractionPayload();
        if (p.position != null)
        {
            playerInteractor.SetAiPointer(new Vector2(p.position.x, p.position.y));
        }

        switch (msg.command)
        {
            case "ACTIVATE":
                playerInteractor.SetControlMode(PlayerInteractor.ControlSourceMode.HandPointer);
                HUD.ShowMessage("Hand Control Active", 2f);
                break;

            case "SELECT":
                playerInteractor.ExternalSelect();
                break;

            case "GRAB":
                playerInteractor.ExternalBeginGrab();
                break;

            case "RELEASE":
                playerInteractor.ExternalEndGrab();
                break;

            case "MOVE":
                playerInteractor.ExternalMove(new Vector2(p.dx, p.dy));
                break;

            case "ROTATE":
                playerInteractor.ExternalRotate(new Vector2(p.dx, p.dy));
                break;

            case "SCALE":
                playerInteractor.ExternalScale(Mathf.Abs(p.delta) > 0.0001f ? p.delta : scaleStepFactor);
                break;

            case "SWITCH_MODE":
                var nextMode = playerInteractor.CycleAiToolMode();
                HUD.ShowMessage($"Hand Tool: {nextMode}", 2f);
                NotifyWebState("tool_mode", nextMode.ToString());
                break;

            case "MOVE_LEFT":
                if (msg.source != "camera" && playerController != null) playerController.AddExternalLook(-swipeLookDegrees, 0f);
                break;

            case "MOVE_RIGHT":
                if (msg.source != "camera" && playerController != null) playerController.AddExternalLook(swipeLookDegrees, 0f);
                break;

            case "MOVE_UP":
                if (msg.source != "camera" && playerController != null) playerController.AddExternalLook(0f, -swipeLookDegrees * 0.6f);
                break;

            case "MOVE_DOWN":
                if (msg.source != "camera" && playerController != null) playerController.AddExternalLook(0f, swipeLookDegrees * 0.6f);
                break;

            case "CANCEL":
                playerInteractor.ExternalCancel();
                break;

            case "RESET":
                playerInteractor.ExternalCancel();
                if (AssemblyManager.Instance != null) AssemblyManager.Instance.SplitLast();
                break;
        }
    }

    public static void NotifyWebState(string kind, string detail)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        try
        {
            string safeDetail = (detail ?? "").Replace("\"", "'");
            Kineverse_OnStateUpdate($"{{\"kind\":\"{kind}\",\"detail\":\"{safeDetail}\"}}");
        }
        catch { }
#endif
    }

#if !UNITY_WEBGL || UNITY_EDITOR
    private TcpListener _listener;
    private Thread _listenThread;
    private volatile bool _running;

    private void StartWsServer()
    {
        try
        {
            _running = true;
            _listener = new TcpListener(IPAddress.Loopback, listenPort);
            _listener.Start();
            _listenThread = new Thread(AcceptLoop) { IsBackground = true };
            _listenThread.Start();
            Debug.Log($"[KineverseBridge] WebSocket Server đang lắng nghe tại ws://127.0.0.1:{listenPort}/interaction");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[KineverseBridge] Không mở được port {listenPort}: {ex.Message}");
        }
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            try
            {
                if (!_listener.Pending()) { Thread.Sleep(15); continue; }
                var client = _listener.AcceptTcpClient();
                ThreadPool.QueueUserWorkItem(_ => HandleWsClient(client));
            }
            catch { if (!_running) break; }
        }
    }

    private void HandleWsClient(TcpClient client)
    {
        try
        {
            using (client)
            {
                NetworkStream stream = client.GetStream();
                byte[] buf = new byte[4096];
                int len = stream.Read(buf, 0, buf.Length);
                if (len <= 0) return;

                string req = Encoding.UTF8.GetString(buf, 0, len);
                if (!req.Contains("Sec-WebSocket-Key")) return;

                string key = ExtractHeader(req, "Sec-WebSocket-Key");
                byte[] hash = SHA1.Create().ComputeHash(Encoding.UTF8.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"));
                string accept = Convert.ToBase64String(hash);
                string handshake =
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
                byte[] hdr = Encoding.UTF8.GetBytes(handshake);
                stream.Write(hdr, 0, hdr.Length);

                while (_running && client.Connected)
                {
                    if (!ReadWsFrame(stream, out int opcode, out string text)) break;
                    if (opcode == 0x8) break; // close
                    if (opcode == 0x9) { SendWsFrame(stream, 0xA, text); continue; } // ping -> pong
                    if (opcode != 0x1 || string.IsNullOrEmpty(text)) continue;

                    if (text.Contains("\"type\":\"connect\"") || text.Contains("\"type\": \"connect\""))
                    {
                        SendWsText(stream, "{\"type\":\"connect_ack\",\"protocol\":\"kineverse-interaction/1.0\",\"server\":\"unity-kineverse\"}");
                        continue;
                    }
                    if (text.Contains("\"type\":\"ping\"") || text.Contains("\"type\": \"ping\""))
                    {
                        SendWsText(stream, "{\"type\":\"pong\"}");
                        continue;
                    }

                    _rawQueue.Enqueue(text);

                    if (text.Contains("\"type\":\"interaction\"") || text.Contains("\"type\": \"interaction\""))
                    {
                        string msgId = ExtractJsonField(text, "message_id");
                        double ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
                        SendWsText(stream, $"{{\"type\":\"interaction_ack\",\"message_id\":\"{msgId}\",\"status\":\"ok\",\"timestamp\":{ts.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}");
                    }
                }
            }
        }
        catch { }
    }

    private static bool ReadWsFrame(NetworkStream stream, out int opcode, out string text)
    {
        opcode = 0;
        text = "";
        int b0 = stream.ReadByte();
        if (b0 < 0) return false;
        int b1 = stream.ReadByte();
        if (b1 < 0) return false;
        opcode = b0 & 0x0F;
        bool masked = (b1 & 0x80) != 0;
        long payLen = b1 & 0x7F;
        if (payLen == 126)
        {
            int hi = stream.ReadByte(), lo = stream.ReadByte();
            if (hi < 0 || lo < 0) return false;
            payLen = (hi << 8) | lo;
        }
        else if (payLen == 127)
        {
            payLen = 0;
            for (int i = 0; i < 8; i++)
            {
                int b = stream.ReadByte();
                if (b < 0) return false;
                payLen = (payLen << 8) | (uint)b;
            }
        }
        if (payLen > 1024 * 1024) return false;
        byte[] mask = new byte[4];
        if (masked && ReadExact(stream, mask, 4) < 4) return false;
        byte[] data = new byte[payLen];
        if (payLen > 0 && ReadExact(stream, data, (int)payLen) < payLen) return false;
        if (masked) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i % 4];
        text = Encoding.UTF8.GetString(data);
        return true;
    }

    private static int ReadExact(NetworkStream stream, byte[] buf, int count)
    {
        int total = 0;
        while (total < count)
        {
            int n = stream.Read(buf, total, count - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static void SendWsText(NetworkStream stream, string text) => SendWsFrame(stream, 0x1, text);

    private static void SendWsFrame(NetworkStream stream, int opcode, string text)
    {
        byte[] payload = Encoding.UTF8.GetBytes(text);
        byte[] frame;
        if (payload.Length < 126)
        {
            frame = new byte[2 + payload.Length];
            frame[0] = (byte)(0x80 | opcode);
            frame[1] = (byte)payload.Length;
            Array.Copy(payload, 0, frame, 2, payload.Length);
        }
        else
        {
            frame = new byte[4 + payload.Length];
            frame[0] = (byte)(0x80 | opcode);
            frame[1] = 126;
            frame[2] = (byte)((payload.Length >> 8) & 0xFF);
            frame[3] = (byte)(payload.Length & 0xFF);
            Array.Copy(payload, 0, frame, 4, payload.Length);
        }
        stream.Write(frame, 0, frame.Length);
    }

    private static string ExtractHeader(string req, string header)
    {
        foreach (string line in req.Split('\n'))
            if (line.StartsWith(header + ":", StringComparison.OrdinalIgnoreCase))
                return line.Substring(line.IndexOf(':') + 1).Trim();
        return "";
    }

    private static string ExtractJsonField(string json, string field)
    {
        string pat = $"\"{field}\"";
        int idx = json.IndexOf(pat, StringComparison.Ordinal);
        if (idx < 0) return "";
        int colon = json.IndexOf(':', idx + pat.Length);
        if (colon < 0) return "";
        int q1 = json.IndexOf('"', colon + 1);
        if (q1 < 0) return "";
        int q2 = json.IndexOf('"', q1 + 1);
        return q2 > q1 ? json.Substring(q1 + 1, q2 - q1 - 1) : "";
    }

    void OnDestroy()
    {
        _running = false;
        try { _listener?.Stop(); } catch { }
        if (Instance == this) Instance = null;
    }
#endif
}
