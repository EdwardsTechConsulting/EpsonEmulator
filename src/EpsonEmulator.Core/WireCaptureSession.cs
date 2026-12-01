using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;

namespace EpsonEmulator.Core
{
    internal sealed class WireCaptureSession : IDisposable
    {
        private StreamWriter _journal;
        private FileStream _incoming;
        private FileStream _outgoing;
        private readonly Action<string> _report;
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        public string ConnectionId { get; } = Guid.NewGuid().ToString("N");
        public string JournalPath { get; private set; } = "";
        public string Error { get; private set; } = "";

        public WireCaptureSession(string directory, IPEndPoint source, IPEndPoint local, Action<string> report)
        {
            _report = report;
            if (string.IsNullOrWhiteSpace(directory)) return;
            try
            {
                Directory.CreateDirectory(directory);
                var prefix = Path.Combine(Path.GetFullPath(directory), DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + ConnectionId);
                _incoming = new FileStream(prefix + ".bin", FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                _outgoing = new FileStream(prefix + ".replies.bin", FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                _journal = new StreamWriter(new FileStream(prefix + ".capture.jsonl", FileMode.CreateNew, FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
                JournalPath = prefix + ".capture.jsonl";
                Write(new { Type = "Start", CaptureVersion = "1.0", Timestamp = DateTimeOffset.UtcNow, ConnectionId,
                    SourceAddress = source?.Address.ToString() ?? "", SourcePort = source?.Port ?? 0,
                    LocalAddress = local?.Address.ToString() ?? "", LocalPort = local?.Port ?? 0 });
                _report("Capturing connection " + ConnectionId + " to " + JournalPath);
            }
            catch (Exception ex) { Disable(ex); }
        }

        public void Received(byte[] bytes, int count) => RecordBytes("Received", _incoming, bytes, count);
        public void Sent(byte[] bytes) => RecordBytes("Sent", _outgoing, bytes, bytes.Length);

        private void RecordBytes(string type, FileStream binary, byte[] bytes, int count)
        {
            if (_journal == null) return;
            try
            {
                var offset = binary.Position;
                binary.Write(bytes, 0, count);
                binary.Flush();
                Write(new { Type = type, Timestamp = DateTimeOffset.UtcNow, ElapsedMilliseconds = _elapsed.ElapsedMilliseconds,
                    Offset = offset, ByteCount = count, DataBase64 = Convert.ToBase64String(bytes, 0, count) });
            }
            catch (Exception ex) { Disable(ex); }
        }

        public void Job(ReceiptJob job)
        {
            if (_journal == null) return;
            try { Write(new { Type = "Job", Timestamp = DateTimeOffset.UtcNow, ElapsedMilliseconds = _elapsed.ElapsedMilliseconds,
                job.JobId, job.CompletionReason, PrintByteCount = job.ByteCount }); }
            catch (Exception ex) { Disable(ex); }
        }

        public void Complete(string reason)
        {
            if (_journal == null) return;
            try { Write(new { Type = "Completed", Timestamp = DateTimeOffset.UtcNow, ElapsedMilliseconds = _elapsed.ElapsedMilliseconds, CompletionReason = reason }); }
            catch (Exception ex) { Disable(ex); }
        }

        private void Write<T>(T record) => _journal.WriteLine(JsonSerializer.Serialize(record));

        private void Disable(Exception error)
        {
            Error = error.Message;
            CloseStreams();
            _report("Wire capture failed for connection " + ConnectionId + ": " + error.Message + ". Receipt processing continues.");
        }

        private void CloseStreams()
        {
            // A failed diagnostic archive must not prevent normal receipt capture or shutdown.
            try { _journal?.Dispose(); } catch (IOException) { }
            try { _incoming?.Dispose(); } catch (IOException) { }
            try { _outgoing?.Dispose(); } catch (IOException) { }
            _journal = null;
            _incoming = null;
            _outgoing = null;
        }

        public void Dispose() => CloseStreams();
    }
}
