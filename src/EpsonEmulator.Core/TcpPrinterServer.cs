using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace EpsonEmulator.Core
{
    public sealed class TcpPrinterServer : IDisposable
    {
        private TcpListener _listener;
        private CancellationTokenSource _cts;
        private Task _acceptTask = Task.CompletedTask;
        private Task _stopTask = Task.CompletedTask;
        private bool _disposed;
        private static readonly TimeSpan JobIdleTimeout = TimeSpan.FromMilliseconds(1500);

        public bool IsRunning { get; private set; }
        public string CaptureDirectory { get; set; }
        public IPEndPoint LocalEndpoint => _listener?.LocalEndpoint as IPEndPoint;
        public event EventHandler<string> StatusChanged;
        public event EventHandler<ReceiptJob> JobReceived;
        public event EventHandler<Exception> ListenerError;

        public void Start(IPAddress bindAddress, int port)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(TcpPrinterServer));
            if (IsRunning) return;
            if (!_stopTask.IsCompleted) throw new InvalidOperationException("The listener is still stopping.");
            if (port < 0 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port), "Port must be 0-65535.");

            var listener = new TcpListener(bindAddress, port);
            listener.Start();
            _listener = listener;
            _cts = new CancellationTokenSource();
            IsRunning = true;
            var token = _cts.Token;
            var captureDirectory = CaptureDirectory;
            _acceptTask = Task.Run(() => AcceptLoop(listener, token, captureDirectory));
            OnStatusChanged("Listening on " + bindAddress + ":" + port);
        }

        public void Stop()
        {
            StopAsync().GetAwaiter().GetResult();
        }

        public Task StopAsync()
        {
            if (!IsRunning) return _stopTask;
            IsRunning = false;
            _cts.Cancel();
            _listener.Stop();
            _stopTask = FinishStop(_acceptTask, _cts);
            OnStatusChanged("Stopped");
            return _stopTask;
        }

        private static async Task FinishStop(Task acceptTask, CancellationTokenSource cts)
        {
            try { await acceptTask.ConfigureAwait(false); }
            finally { cts.Dispose(); }
        }

        public void Dispose()
        {
            Stop();
            _disposed = true;
        }

        private async Task AcceptLoop(TcpListener listener, CancellationToken token, string captureDirectory)
        {
            var clients = new List<Task>();
            try
            {
                while (!token.IsCancellationRequested)
                {
                    try
                    {
                        var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                        clients.RemoveAll(task => task.IsCompleted);
                        clients.Add(Task.Run(() => HandleClientSafely(client, token, captureDirectory)));
                    }
                    catch (ObjectDisposedException) when (token.IsCancellationRequested) { break; }
                    catch (SocketException) when (token.IsCancellationRequested) { break; }
                    catch (Exception ex) { OnListenerError(ex); }
                }
            }
            finally
            {
                // Includes synchronous job sinks (such as JSON saving), not just socket shutdown.
                await Task.WhenAll(clients).ConfigureAwait(false);
            }
        }

        private async Task HandleClientSafely(TcpClient client, CancellationToken token, string captureDirectory)
        {
            try { await HandleClient(client, token, captureDirectory).ConfigureAwait(false); }
            catch (Exception ex)
            {
                client.Dispose();
                OnListenerError(ex);
            }
        }

        private async Task HandleClient(TcpClient client, CancellationToken token, string captureDirectory)
        {
            var remote = client.Client.RemoteEndPoint as IPEndPoint;
            OnStatusChanged("Connection from " + (remote == null ? "unknown" : remote.ToString()));
            using (client)
            using (token.Register(() => client.Dispose()))
            using (var buffer = new MemoryStream())
            using (var capture = new WireCaptureSession(captureDirectory, remote, client.Client.LocalEndPoint as IPEndPoint, OnStatusChanged))
            {
                var readBuffer = new byte[8192];
                var statusFilter = new RealTimeStatusFilter();
                var sincePrintData = Stopwatch.StartNew();
                var completionReason = "ConnectionClosed";
                try
                {
                    using (var stream = client.GetStream())
                    {
                        // Keep one read outstanding when an idle period completes a receipt.
                        // Starting another read would lose bytes or race on the same buffer.
                        var pendingRead = stream.ReadAsync(readBuffer, 0, readBuffer.Length, token);
                        while (true)
                        {
                            if (buffer.Length > 0 && !pendingRead.IsCompleted)
                            {
                                var remaining = JobIdleTimeout - sincePrintData.Elapsed;
                                if (remaining > TimeSpan.Zero)
                                    await Task.WhenAny(pendingRead, Task.Delay(remaining, token)).ConfigureAwait(false);
                                if (!token.IsCancellationRequested && !pendingRead.IsCompleted)
                                {
                                    PublishJob(buffer, remote, "IdleTimeout", capture);
                                    continue;
                                }
                            }

                            var read = await pendingRead.ConfigureAwait(false);
                            if (read == 0) break;

                            capture.Received(readBuffer, read);
                            var previousLength = buffer.Length;
                            var responses = new List<byte>();
                            statusFilter.Process(readBuffer, read, buffer, responses);

                            if (buffer.Length > previousLength) sincePrintData.Restart();
                            OnStatusChanged("Received " + read + " bytes from " + remote +
                                "; " + buffer.Length + " print bytes pending; " + responses.Count + " status queries answered" +
                                "; hex: " + BitConverter.ToString(readBuffer, 0, Math.Min(read, 32)).Replace("-", " ") +
                                (read > 32 ? " ..." : ""));

                            // Preserve a completed read even if stop raced with its continuation.
                            if (token.IsCancellationRequested) break;
                            if (responses.Count > 0)
                            {
                                var responseBytes = responses.ToArray();
                                await stream.WriteAsync(responseBytes, 0, responseBytes.Length, token).ConfigureAwait(false);
                                capture.Sent(responseBytes);
                                await stream.FlushAsync(token).ConfigureAwait(false);
                            }
                            // Continuous status traffic must not keep an order buffered forever.
                            if (buffer.Length > 0 && sincePrintData.Elapsed >= JobIdleTimeout)
                                PublishJob(buffer, remote, "IdleTimeout", capture);
                            pendingRead = stream.ReadAsync(readBuffer, 0, readBuffer.Length, token);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (ObjectDisposedException) when (token.IsCancellationRequested) { }
                catch (IOException ex)
                {
                    completionReason = "ConnectionError";
                    if (!token.IsCancellationRequested) OnListenerError(ex);
                }

                if (token.IsCancellationRequested) completionReason = "ListenerStopped";
                statusFilter.Flush(buffer);
                PublishJob(buffer, remote, completionReason, capture);
                capture.Complete(completionReason);
                OnStatusChanged("Disconnected " + remote);
            }
        }

        private void PublishJob(MemoryStream buffer, IPEndPoint remote, string completionReason, WireCaptureSession capture)
        {
            if (buffer.Length == 0) return;
            // A parser carries mutable state, so each job needs its own instance.
            var job = new EscPosParser().Parse(buffer.ToArray(), remote?.Address.ToString() ?? "", remote?.Port ?? 0, completionReason);
            job.ConnectionId = capture.ConnectionId;
            job.CapturePath = capture.JournalPath;
            capture.Job(job);
            if (!string.IsNullOrEmpty(capture.Error))
                job.Diagnostics.Add(new CommandDiagnostic { Command = "Capture", Severity = "Warning", Message = "Diagnostic archive failed: " + capture.Error });
            buffer.SetLength(0);
            buffer.Position = 0;
            OnJobReceived(job);
            OnStatusChanged("Received job " + job.JobId + " (" + job.ByteCount + " bytes; " + completionReason + ")");
        }

        private void OnStatusChanged(string message)
        {
            StatusChanged?.Invoke(this, message);
        }

        private void OnJobReceived(ReceiptJob job)
        {
            JobReceived?.Invoke(this, job);
        }

        private void OnListenerError(Exception exception)
        {
            ListenerError?.Invoke(this, exception);
        }
    }
}
