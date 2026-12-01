using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace EpsonEmulator.Core
{
    public static class CaptureReplay
    {
        private const int MaximumFileBytes = 64 * 1024 * 1024;

        public static List<ReceiptJob> ReadJobs(string path)
        {
            path = Path.GetFullPath(path);
            byte[] bytes;
            // Read a bounded snapshot, including when the diagnostic writer is still appending.
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var length = stream.Length;
                if (length > MaximumFileBytes) throw new InvalidDataException("Replay files must be 64 MB or smaller. Choose a smaller capture or receipt JSON.");
                using (var reader = new BinaryReader(stream)) bytes = reader.ReadBytes((int)length);
            }
            if (path.EndsWith(".capture.jsonl", StringComparison.OrdinalIgnoreCase)) return ReadTranscript(bytes, path);
            if (path.EndsWith(".replies.bin", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose the incoming .bin capture or .capture.jsonl transcript, rather than the status-reply binary.");
            if (path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            {
                using (var print = new MemoryStream())
                {
                    var filter = new RealTimeStatusFilter();
                    filter.Process(bytes, bytes.Length, print, new List<byte>());
                    filter.Flush(print);
                    var jobs = new List<ReceiptJob>();
                    AddJob(jobs, print, path, "", 0, "", "Replay", "", DateTimeOffset.Now);
                    return jobs;
                }
            }
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Choose an incoming .bin, a .capture.jsonl transcript, or an emulator receipt .json file.");
            using (var document = JsonDocument.Parse(bytes))
            {
                var root = document.RootElement;
                if (!root.TryGetProperty("RawBytesBase64", out var raw)) throw new InvalidDataException("This JSON file does not contain an emulator print payload.");
                using (var print = new MemoryStream(Convert.FromBase64String(raw.GetString())))
                {
                    var jobs = new List<ReceiptJob>();
                    // Receipt JSON already excludes status commands. Do not filter its print bytes again.
                    AddJob(jobs, print, path, String(root, "SourceAddress"), Integer(root, "SourcePort"), String(root, "ConnectionId"),
                        String(root, "CompletionReason", "Replay"), String(root, "JobId"), Timestamp(root, "ReceivedAt"));
                    return jobs;
                }
            }
        }

        private static List<ReceiptJob> ReadTranscript(byte[] bytes, string path)
        {
            var jobs = new List<ReceiptJob>();
            var filter = new RealTimeStatusFilter();
            var responses = new List<byte>();
            var started = false;
            var completed = false;
            var source = "";
            var sourcePort = 0;
            var connectionId = "";
            using (var print = new MemoryStream())
            using (var lines = new StringReader(Encoding.UTF8.GetString(bytes)))
            {
                string line;
                while ((line = lines.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    JsonDocument document;
                    try { document = JsonDocument.Parse(line); }
                    catch (JsonException) when (lines.Peek() == -1) { completed = false; break; } // Interrupted final write; keep the valid prefix.
                    using (document)
                    {
                        var record = document.RootElement;
                        var type = String(record, "Type");
                        if (completed) throw new InvalidDataException("Capture contains records after its completion marker.");
                        if (!started && type != "Start") throw new InvalidDataException("Capture is missing its start record.");
                        switch (type)
                        {
                            case "Start":
                                if (started || String(record, "CaptureVersion") != "1.0") throw new InvalidDataException("Unsupported or repeated capture header.");
                                started = true;
                                source = String(record, "SourceAddress");
                                sourcePort = Integer(record, "SourcePort");
                                connectionId = String(record, "ConnectionId");
                                break;
                            case "Received":
                                var data = Convert.FromBase64String(String(record, "DataBase64"));
                                if (data.Length != Integer(record, "ByteCount")) throw new InvalidDataException("Capture receive length does not match its data.");
                                responses.Clear();
                                filter.Process(data, data.Length, print, responses);
                                break;
                            case "Sent":
                                // Kept in the archive for diagnostics; never transmit replies during offline replay.
                                break;
                            case "Job":
                                var reason = String(record, "CompletionReason", "Replay");
                                if (reason != "IdleTimeout") filter.Flush(print);
                                if (print.Length != Integer(record, "PrintByteCount")) throw new InvalidDataException("Capture job boundary does not match its print bytes.");
                                AddJob(jobs, print, path, source, sourcePort, connectionId, reason, String(record, "JobId"), Timestamp(record, "Timestamp"));
                                print.SetLength(0);
                                print.Position = 0;
                                break;
                            case "Completed":
                                completed = true;
                                break;
                            default:
                                throw new InvalidDataException("Unknown capture record: " + type);
                        }
                    }
                }
                if (!started) throw new InvalidDataException("Capture is missing its start record.");
                filter.Flush(print);
                if (print.Length > 0)
                {
                    AddJob(jobs, print, path, source, sourcePort, connectionId, "IncompleteCapture", "", DateTimeOffset.Now);
                    completed = false;
                }
                if (!completed)
                    foreach (var job in jobs) job.Diagnostics.Add(new CommandDiagnostic { Severity = "Warning", Command = "Replay",
                        Message = "This capture has no complete ending. Only the recorded prefix is available." });
            }
            return jobs;
        }

        private static void AddJob(List<ReceiptJob> jobs, MemoryStream print, string path, string source, int port,
            string connectionId, string reason, string originalJobId, DateTimeOffset receivedAt)
        {
            if (print.Length == 0) return;
            var job = new EscPosParser().Parse(print.ToArray(), source, port, reason);
            job.ReceivedAt = receivedAt;
            job.ConnectionId = connectionId;
            job.ReplaySourcePath = path;
            job.OriginalJobId = originalJobId;
            jobs.Add(job);
        }

        private static string String(JsonElement root, string name, string fallback = "") =>
            root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : fallback;
        private static int Integer(JsonElement root, string name) => root.TryGetProperty(name, out var value) ? value.GetInt32() : 0;
        private static DateTimeOffset Timestamp(JsonElement root, string name) =>
            root.TryGetProperty(name, out var value) && value.TryGetDateTimeOffset(out var result) ? result : DateTimeOffset.Now;
    }
}
