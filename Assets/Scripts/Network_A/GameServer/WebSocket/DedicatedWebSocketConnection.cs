using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Network_A.GameServer.Protocol;
using Network_A.Realtime.Protocol;

namespace Network_A.GameServer.WebSocket
{
    public class DedicatedWebSocketConnection
    {
        private const int CloseWriteDrainTimeoutMilliseconds = 2000;
        private const int CloseFrameWriteTimeoutMilliseconds = 2000;

        private readonly TcpClient tcpClient;
        private readonly object stateLock = new object();
        private readonly SemaphoreSlim writeGate = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource abortCts = new CancellationTokenSource();
        private readonly CancellationTokenSource writeLifetimeCts;
        private NetworkStream stream;
        private bool closingStarted;
        private TaskCompletionSource<bool> closeCompletion;

        public string ConnectionId { get; private set; }
        public string RemoteEndPoint { get; private set; }
        public bool IsOpen { get; private set; }

        public event Action<DedicatedWebSocketConnection> Opened;
        public event Action<DedicatedWebSocketConnection, string> TextReceived;
        public event Action<DedicatedWebSocketConnection, string> Closed;

        //* این تابع یک کانکشن جدید وب سوکت را با تی سی پی کلاینت ورودی می سازد.
        public DedicatedWebSocketConnection(TcpClient tcpClient, CancellationToken serverCancellationToken)
        {
            this.tcpClient = tcpClient;
            writeLifetimeCts = CancellationTokenSource.CreateLinkedTokenSource(
                serverCancellationToken,
                abortCts.Token);

            ConnectionId = Guid.NewGuid().ToString("N");
            RemoteEndPoint = tcpClient.Client.RemoteEndPoint != null
                ? tcpClient.Client.RemoteEndPoint.ToString()
                : "unknown";
        }

        //* این تابع هندشیک وب سوکت را انجام می دهد و سپس حلقه دریافت پیام را شروع می کند.
        public async Task StartAsync()
        {
            try
            {
                CancellationToken connectionToken = writeLifetimeCts.Token;
                NetworkStream openedStream = tcpClient.GetStream();
                bool streamAssigned;

                lock (stateLock)
                {
                    streamAssigned = !closingStarted;
                    if (streamAssigned) stream = openedStream;
                }

                if (!streamAssigned)
                {
                    try
                    {
                        openedStream.Close();
                    }
                    catch
                    {
                    }

                    await CloseAsync("closed");
                    return;
                }

                await PerformHandshakeAsync(connectionToken);

                bool opened;
                lock (stateLock)
                {
                    opened = !closingStarted;
                    if (opened) IsOpen = true;
                }

                if (!opened)
                {
                    await CloseAsync("closed");
                    return;
                }

                Opened?.Invoke(this);

                if (!IsOpen)
                {
                    await CloseAsync("closed");
                    return;
                }

                await SendServerHelloAsync(connectionToken);

                await ReceiveLoopAsync(connectionToken);
            }
            catch (OperationCanceledException)
            {
                await CloseAsync("cancelled");
            }
            catch (Exception ex)
            {
                await CloseAsync(ex.Message);
            }
        }

        //* این تابع پیام آماده بودن سرور را با اِنولوپ استاندارد برای کلاینت می فرستد.
        private async Task SendServerHelloAsync(CancellationToken cancellationToken)
        {
            string payloadJson = "{\"message\":\"unity_dedicated_websocket_ready\"}";
            string envelopeJson = DedicatedRealtimeEnvelopeCodec.WrapSystemPayload(RealtimeMessageTypes.ServerHello, payloadJson);

            await SendTextAsync(envelopeJson, cancellationToken);
        }

        //* این تابع یک پیام متنی را برای کلاینت ارسال می کند.
        public async Task SendTextAsync(string text, CancellationToken cancellationToken = default)
        {
            if (!IsOpen) return;

            byte[] frame = DedicatedWebSocketFrameCodec.BuildTextFrame(text);
            await WriteBytesAsync(frame, cancellationToken, false).ConfigureAwait(false);
        }

        //* این تابع کانکشن را با ارسال فریم کلوز می بندد.
        public Task CloseAsync(string reason)
        {
            TaskCompletionSource<bool> ownedCompletion;

            lock (stateLock)
            {
                if (closeCompletion != null) return closeCompletion.Task;

                closingStarted = true;
                IsOpen = false;
                ownedCompletion = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                closeCompletion = ownedCompletion;
            }

            _ = CompleteCloseAsync(reason, ownedCompletion);
            return ownedCompletion.Task;
        }

        //* این تابع هندشیک اچ تی تی پی آپگرید وب سوکت را انجام می دهد.
        private async Task PerformHandshakeAsync(CancellationToken cancellationToken)
        {
            string requestText = await ReadHttpHeaderAsync(cancellationToken);
            Dictionary<string, string> headers = ParseHeaders(requestText);

            if (!headers.TryGetValue("sec-websocket-key", out string websocketKey))
            {
                throw new InvalidOperationException("Missing Sec-WebSocket-Key.");
            }

            string acceptKey = CreateWebSocketAcceptKey(websocketKey);

            string response =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Accept: " + acceptKey + "\r\n" +
                "\r\n";

            byte[] responseBytes = Encoding.ASCII.GetBytes(response);

            bool written = await WriteBytesAsync(responseBytes, cancellationToken, true)
                .ConfigureAwait(false);

            if (!written)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }

        //* این تابع حلقه دریافت پیام های وب سوکت را تا زمان قطع کانکشن اجرا می کند.
        private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && IsOpen)
            {
                DedicatedWebSocketFrame frame = await DedicatedWebSocketFrameCodec.ReadFrameAsync(stream, cancellationToken);

                if (frame.IsClose())
                {
                    await CloseAsync("client_closed");
                    return;
                }

                if (frame.IsPing())
                {
                    byte[] pong = DedicatedWebSocketFrameCodec.BuildPongFrame(frame.payload);
                    await WriteBytesAsync(pong, cancellationToken, false).ConfigureAwait(false);
                    continue;
                }

                if (frame.IsPong())
                {
                    continue;
                }

                if (frame.IsText())
                {
                    string text = frame.ReadText();
                    TextReceived?.Invoke(this, text);
                    continue;
                }
            }
        }

        //* این تابع هدر اچ تی تی پی اولیه کلاینت را تا پایان هدر می خواند.
        private async Task<string> ReadHttpHeaderAsync(CancellationToken cancellationToken)
        {
            List<byte> bytes = new List<byte>();
            byte[] buffer = new byte[1];

            while (!cancellationToken.IsCancellationRequested)
            {
                int read = await stream.ReadAsync(buffer, 0, 1, cancellationToken);

                if (read <= 0)
                {
                    throw new InvalidOperationException("Client disconnected during websocket handshake.");
                }

                bytes.Add(buffer[0]);

                int count = bytes.Count;

                if (count >= 4 &&
                    bytes[count - 4] == '\r' &&
                    bytes[count - 3] == '\n' &&
                    bytes[count - 2] == '\r' &&
                    bytes[count - 1] == '\n')
                {
                    return Encoding.ASCII.GetString(bytes.ToArray());
                }

                if (bytes.Count > 8192)
                {
                    throw new InvalidOperationException("Websocket handshake header is too large.");
                }
            }

            throw new OperationCanceledException();
        }

        //* این تابع هدرهای اچ تی تی پی هندشیک را به دیکشنری تبدیل می کند.
        private Dictionary<string, string> ParseHeaders(string requestText)
        {
            Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = requestText.Split(new[] { "\r\n" }, StringSplitOptions.None);

            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];

                if (string.IsNullOrWhiteSpace(line)) continue;

                int separatorIndex = line.IndexOf(':');

                if (separatorIndex <= 0) continue;

                string key = line.Substring(0, separatorIndex).Trim().ToLowerInvariant();
                string value = line.Substring(separatorIndex + 1).Trim();

                headers[key] = value;
            }

            return headers;
        }

        //* این تابع کلید پاسخ وب سوکت را طبق قرارداد استاندارد می سازد.
        private string CreateWebSocketAcceptKey(string websocketKey)
        {
            string raw = websocketKey.Trim() + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

            using (SHA1 sha1 = SHA1.Create())
            {
                byte[] hash = sha1.ComputeHash(Encoding.ASCII.GetBytes(raw));
                return Convert.ToBase64String(hash);
            }
        }

        //* این تابع کانکشن را تمیز می بندد و رویداد کلوز را فقط یک بار صدا می زند.
        private async Task<bool> WriteBytesAsync(
            byte[] bytes,
            CancellationToken cancellationToken,
            bool allowWhenNotOpen)
        {
            if (bytes == null || bytes.Length == 0) return true;
            if (!allowWhenNotOpen && !IsOpen) return false;

            CancellationTokenSource linkedCts = null;
            CancellationToken lifetimeToken = writeLifetimeCts.Token;
            CancellationToken writeToken = lifetimeToken;

            if (cancellationToken.CanBeCanceled &&
                cancellationToken != lifetimeToken)
            {
                linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                    lifetimeToken,
                    cancellationToken);
                writeToken = linkedCts.Token;
            }

            bool gateAcquired = false;

            try
            {
                await writeGate.WaitAsync(writeToken).ConfigureAwait(false);
                gateAcquired = true;

                NetworkStream targetStream;

                lock (stateLock)
                {
                    if (closingStarted || stream == null) return false;
                    if (!allowWhenNotOpen && !IsOpen) return false;
                    targetStream = stream;
                }

                await targetStream.WriteAsync(bytes, 0, bytes.Length, writeToken)
                    .ConfigureAwait(false);
                await targetStream.FlushAsync(writeToken).ConfigureAwait(false);
                return true;
            }
            finally
            {
                if (gateAcquired) writeGate.Release();
                linkedCts?.Dispose();
            }
        }

        private async Task CompleteCloseAsync(
            string reason,
            TaskCompletionSource<bool> completion)
        {
            string normalizedReason = string.IsNullOrWhiteSpace(reason) ? "closed" : reason;

            try
            {
                NetworkStream targetStream;
                lock (stateLock)
                {
                    targetStream = stream;
                }

                if (targetStream != null)
                {
                    bool gateAcquired = false;

                    try
                    {
                        gateAcquired = await writeGate
                            .WaitAsync(CloseWriteDrainTimeoutMilliseconds)
                            .ConfigureAwait(false);
                    }
                    catch
                    {
                        gateAcquired = false;
                    }

                    if (gateAcquired)
                    {
                        try
                        {
                            await WriteCloseFrameBestEffortAsync(targetStream)
                                .ConfigureAwait(false);
                        }
                        finally
                        {
                            writeGate.Release();
                        }
                    }
                    else
                    {
                        ForceAbort();
                    }
                }

                CloseTransport();
            }
            catch
            {
            }
            finally
            {
                CloseTransport();

                try
                {
                    Closed?.Invoke(this, normalizedReason);
                }
                catch
                {
                }

                completion.TrySetResult(true);
            }
        }

        private async Task WriteCloseFrameBestEffortAsync(NetworkStream targetStream)
        {
            byte[] closeFrame = DedicatedWebSocketFrameCodec.BuildCloseFrame();

            Task writeTask;
            try
            {
                writeTask = WriteAndFlushAsync(targetStream, closeFrame, abortCts.Token);
            }
            catch
            {
                return;
            }

            Task timeoutTask = Task.Delay(CloseFrameWriteTimeoutMilliseconds);
            Task completed = await Task.WhenAny(writeTask, timeoutTask).ConfigureAwait(false);

            if (completed != writeTask)
            {
                ForceAbort();
                _ = ObserveTask(writeTask);
                return;
            }

            try
            {
                await writeTask.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        private static async Task WriteAndFlushAsync(
            Stream targetStream,
            byte[] bytes,
            CancellationToken cancellationToken)
        {
            await targetStream.WriteAsync(bytes, 0, bytes.Length, cancellationToken)
                .ConfigureAwait(false);
            await targetStream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private static async Task ObserveTask(Task task)
        {
            if (task == null) return;

            try
            {
                await task.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        private void ForceAbort()
        {
            try
            {
                abortCts.Cancel();
            }
            catch
            {
            }

            CloseTransport();
        }

        private void CloseTransport()
        {
            NetworkStream targetStream;

            lock (stateLock)
            {
                targetStream = stream;
                stream = null;
            }

            if (targetStream != null)
            {
                try
                {
                    targetStream.Close();
                }
                catch
                {
                }

                try
                {
                    targetStream.Dispose();
                }
                catch
                {
                }
            }

            try
            {
                tcpClient.Close();
            }
            catch
            {
            }

            try
            {
                tcpClient.Dispose();
            }
            catch
            {
            }
        }

        /*
        توضیح مکتوب فایل:
        این فایل یک کانکشن وب سوکت بین کلاینت و یونیتی ددیکیتد سرور را مدیریت می کند.
        ابتدا هندشیک وب سوکت را انجام می دهد و بعد پیام های متنی را دریافت می کند.
        فعلاً در این فاز فقط اتصال، دریافت متن، پاسخ پینگ و بستن کانکشن پیاده سازی شده است.
        در فاز بعدی پیام auth_ticket از همین مسیر دریافت می شود و به وریفای تیکت وصل خواهد شد.
        */
    }
}
