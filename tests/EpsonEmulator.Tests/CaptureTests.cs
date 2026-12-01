using EpsonEmulator.Core;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace EpsonEmulator.Tests
{
    internal static partial class Program
    {
        private static async Task<bool> WaitFor(Func<bool> ready)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!ready() && DateTime.UtcNow < deadline) await Task.Delay(20);
            return ready();
        }

        private static async Task WireCapturePreservesTrafficAndReplaysJobBoundaries()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EscPosCaptureTests", Guid.NewGuid().ToString("N"));
            var jobs = new ConcurrentQueue<ReceiptJob>();
            var probes = new byte[] { 0x10, 4, 1, 0x10, 4, 2, 0x10, 4, 3, 0x10, 4, 4 };
            var first = Encoding.ASCII.GetBytes("ORDER 101\n").Concat(new byte[] { 0x1D, 0x56, 0 }).ToArray();
            var second = Encoding.ASCII.GetBytes("ORDER 102\n").Concat(new byte[] { 0x1D, 0x56, 65, 0x30, 0x10 }).ToArray();
            using (var server = new TcpPrinterServer { CaptureDirectory = directory })
            {
                server.JobReceived += (sender, job) => jobs.Enqueue(job);
                server.Start(IPAddress.Loopback, 0);
                using (var client = new TcpClient())
                {
                    await client.ConnectAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
                    var stream = client.GetStream();
                    for (var index = 0; index < probes.Length; index++) await stream.WriteAsync(probes, index, 1);
                    var replies = new byte[4];
                    var count = 0;
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                        while (count < replies.Length) count += await stream.ReadAsync(replies, count, replies.Length - count, timeout.Token);
                    Assert(replies.All(value => value == 0x12), "full capture does not delay or alter ready replies");
                    var firstWithPendingStatusPrefix = first.Concat(new byte[] { 0x10 }).ToArray();
                    await stream.WriteAsync(firstWithPendingStatusPrefix, 0, firstWithPendingStatusPrefix.Length);
                    Assert(await WaitFor(() => jobs.Count == 1), "captured persistent connection publishes first idle job");
                    await stream.WriteAsync(new byte[] { 4, 1 }, 0, 2);
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                    {
                        var response = new byte[1];
                        Assert(await stream.ReadAsync(response, 0, 1, timeout.Token) == 1 && response[0] == 0x12,
                            "status probe can span a recorded idle job boundary");
                    }
                    await stream.WriteAsync(second, 0, second.Length);
                }
                Assert(await WaitFor(() => jobs.Count == 2), "captured persistent connection publishes second job on close");
                await server.StopAsync();
            }
            var journal = Directory.GetFiles(directory, "*.capture.jsonl").Single();
            var prefix = journal.Substring(0, journal.Length - ".capture.jsonl".Length);
            var expected = probes.Concat(first).Concat(new byte[] { 0x10, 4, 1 }).Concat(second).ToArray();
            Assert(File.ReadAllBytes(prefix + ".bin").SequenceEqual(expected), "incoming binary preserves every byte including both status handshakes");
            Assert(File.ReadAllBytes(prefix + ".replies.bin").SequenceEqual(Enumerable.Repeat((byte)0x12, 5)), "reply binary preserves all successfully written status bytes");
            var records = File.ReadAllLines(journal).Select(line => JsonDocument.Parse(line)).ToArray();
            try
            {
                Assert(records.First().RootElement.GetProperty("Type").GetString() == "Start" && records.Last().RootElement.GetProperty("Type").GetString() == "Completed", "journal has connection start and completion markers");
                Assert(records.Where(record => record.RootElement.GetProperty("Type").GetString() == "Received")
                    .SelectMany(record => Convert.FromBase64String(record.RootElement.GetProperty("DataBase64").GetString())).SequenceEqual(expected), "standalone transcript contains exact incoming traffic");
                Assert(records.Where(record => record.RootElement.GetProperty("Type").GetString() == "Sent")
                    .All(record => record.RootElement.TryGetProperty("Timestamp", out _) && record.RootElement.TryGetProperty("ElapsedMilliseconds", out _)), "status exchanges have UTC and elapsed timing");
            }
            finally { foreach (var record in records) record.Dispose(); }
            var originals = jobs.ToArray();
            var replay = CaptureReplay.ReadJobs(journal);
            Assert(replay.Count == 2 && replay.Select(LineText).SequenceEqual(new[] { "ORDER 101", "ORDER 102" }), "transcript replay preserves original idle job boundaries");
            Assert(replay.Select(job => job.RawBytesBase64).SequenceEqual(originals.Select(job => job.RawBytesBase64)), "transcript replay preserves pending status prefixes across idle and connection-close boundaries");
            Assert(replay.Select(job => job.OriginalJobId).SequenceEqual(originals.Select(job => job.JobId)), "replay retains original job identity without reusing job IDs");
            Assert(replay.All(job => job.ReplaySourcePath == journal && job.Tickets.Count == 1), "offline replay identifies its source and rebuilds ticket metadata");
            Assert(originals.All(job => job.CapturePath == journal && job.ConnectionId == originals[0].ConnectionId), "live jobs link to the same connection archive");
            var binaryReplay = CaptureReplay.ReadJobs(prefix + ".bin");
            Assert(binaryReplay.Count == 1 && binaryReplay[0].Tickets.Count == 2 && LineText(binaryReplay[0]) == "ORDER 101ORDER 102", "raw binary replay filters status queries and keeps both tickets");

            var incomplete = Path.Combine(directory, "interrupted.capture.jsonl");
            var completeLines = File.ReadAllLines(journal);
            File.WriteAllText(incomplete, string.Join(Environment.NewLine, completeLines.Take(completeLines.Length - 1)) + Environment.NewLine + "{\"Type\":");
            var partial = CaptureReplay.ReadJobs(incomplete);
            Assert(partial.Count == 2 && partial.All(job => job.Diagnostics.Any(d => d.Command == "Replay" && d.Severity == "Warning")), "interrupted final journal write replays the valid prefix with a warning");
            var unflushed = Path.Combine(directory, "unflushed.capture.jsonl");
            File.WriteAllLines(unflushed, completeLines.Where(line => !line.Contains("\"Type\":\"Job\"") && !line.Contains("\"Type\":\"Completed\"")));
            var recovered = CaptureReplay.ReadJobs(unflushed);
            Assert(recovered.Count == 1 && recovered[0].CompletionReason == "IncompleteCapture" && recovered[0].Tickets.Count == 2, "replay recovers print data recorded before a missing job marker");
        }

        private static async Task WireCaptureHandlesStatusOnlyAndConcurrentConnections()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EscPosCaptureTests", Guid.NewGuid().ToString("N"));
            using (var server = new TcpPrinterServer { CaptureDirectory = directory })
            {
                var jobs = 0;
                server.JobReceived += (sender, job) => Interlocked.Increment(ref jobs);
                server.Start(IPAddress.Loopback, 0);
                await PrinterConnectionCheck.CheckAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
                await server.StopAsync();
                var journal = Directory.GetFiles(directory, "*.capture.jsonl").Single();
                Assert(jobs == 0 && CaptureReplay.ReadJobs(journal).Count == 0, "status-only connections are archived without producing live or replayed receipts");
            }
            var concurrent = Path.Combine(directory, "concurrent");
            using (var server = new TcpPrinterServer { CaptureDirectory = concurrent })
            {
                var jobs = 0;
                server.JobReceived += (sender, job) => Interlocked.Increment(ref jobs);
                server.Start(IPAddress.Loopback, 0);
                await Task.WhenAll(Enumerable.Range(0, 4).Select(index => SendClosedOrder(server.LocalEndpoint.Port, "BURST " + index + "\n")));
                Assert(await WaitFor(() => jobs == 4), "four concurrent captured jobs are delivered");
                await server.StopAsync();
            }
            var journals = Directory.GetFiles(concurrent, "*.capture.jsonl");
            Assert(journals.Length == 4 && journals.Distinct().Count() == 4, "concurrent connections get collision-safe diagnostic archives");
            Assert(journals.SelectMany(CaptureReplay.ReadJobs).Select(LineText).OrderBy(text => text)
                .SequenceEqual(Enumerable.Range(0, 4).Select(index => "BURST " + index)), "concurrent diagnostic archives replay independently");
        }

        private static async Task CaptureFailureDoesNotInterruptReceipts()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EscPosCaptureTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var blocked = Path.Combine(directory, "not-a-directory");
            File.WriteAllText(blocked, "occupied");
            using (var server = new TcpPrinterServer { CaptureDirectory = blocked })
            {
                var received = new TaskCompletionSource<ReceiptJob>(TaskCreationOptions.RunContinuationsAsynchronously);
                var messages = new ConcurrentQueue<string>();
                server.JobReceived += (sender, job) => received.TrySetResult(job);
                server.StatusChanged += (sender, message) => messages.Enqueue(message);
                server.Start(IPAddress.Loopback, 0);
                await SendClosedOrder(server.LocalEndpoint.Port, "KEEP PRINTING\n");
                var ready = await Task.WhenAny(received.Task, Task.Delay(5000)) == received.Task;
                Assert(ready, "diagnostic archive failure does not lose the receipt");
                if (ready) Assert(LineText(await received.Task) == "KEEP PRINTING", "print data remains intact after a capture write failure");
                if (ready) Assert((await received.Task).Diagnostics.Any(d => d.Command == "Capture" && d.Severity == "Warning"), "capture failure remains attached to the receipt diagnostics");
                await server.StopAsync();
                Assert(messages.Any(message => message.Contains("Wire capture failed")), "diagnostic archive failure is visible in activity");
            }
        }

        private static void ReplayReadsReceiptJsonAndRejectsInvalidInputs()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EscPosReplayTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var bytes = new byte[] { 0x41, 0x10, 4, 1, 0x42, 0x0A };
            var original = new EscPosParser().Parse(bytes, "10.0.0.61", 1234, "ConnectionClosed");
            var path = new JsonJobWriter(directory).Save(original);
            var replay = CaptureReplay.ReadJobs(path).Single();
            Assert(replay.RawBytesBase64 == original.RawBytesBase64 && replay.JobId != original.JobId && replay.OriginalJobId == original.JobId,
                "receipt JSON replay reparses exact print bytes without filtering them again");
            Assert(replay.SourceAddress == original.SourceAddress && replay.ReceivedAt == original.ReceivedAt && string.IsNullOrEmpty(replay.SavedJsonPath), "replay preserves source metadata without claiming to save a new receipt");
            var replyPath = Path.Combine(directory, "sample.replies.bin");
            File.WriteAllBytes(replyPath, new byte[] { 0x12 });
            ExpectReplayFailure(replyPath, "reply-only binary is not mistaken for print data");
            var invalid = Path.Combine(directory, "invalid.json");
            File.WriteAllText(invalid, "{\"settings\":true}");
            ExpectReplayFailure(invalid, "unrelated JSON is rejected without fabricating receipts");
            var version = Path.Combine(directory, "future.capture.jsonl");
            File.WriteAllText(version, "{\"Type\":\"Start\",\"CaptureVersion\":\"99\"}\n");
            ExpectReplayFailure(version, "unsupported capture versions are rejected");
            var large = Path.Combine(directory, "large.bin");
            try
            {
                using (var stream = File.Create(large)) stream.SetLength(64L * 1024 * 1024 + 1);
                ExpectReplayFailure(large, "oversized replay is rejected before allocating its content");
            }
            finally { File.Delete(large); }
        }

        private static void ExpectReplayFailure(string path, string message)
        {
            try { CaptureReplay.ReadJobs(path); Assert(false, message); }
            catch (InvalidDataException) { Assert(true, message); }
        }
    }
}
