using EpsonEmulator.Core;
using System;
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
        private static int _failures;

        private static async Task<int> Main()
        {
            ParserCapturesTextStylesAndEvents();
            ParserKeepsPreviouslyReturnedJobs();
            ParserKeepsImagePayloadsOutOfTicketText();
            ParserConsumesPositionAndCutParameters();
            ParserRejectsIncompleteAndInvalidPayloads();
            ParserSeparatesTicketBurstsWithoutLosingTheJob();
            ParserHandlesTicketBoundaryEdgeCases();
            JsonWriterPersistsStableSchemaAndRawBytes();
            BindAddressParserValidatesConfiguredAddress();
            LanAddressDiscoveryRejectsUnusableAddresses();
            await TcpServerReceivesRepresentativeJob();
            await TcpServerPublishesWhileConnectionStaysOpen();
            await TcpServerStopsAndRestartsWithoutLosingBufferedData();
            await TcpServerKeepsConcurrentClientsSeparate();
            await TcpServerWaitsForSavingOnStop();
            await TcpServerSavesConcurrentCapturesOnDispose();
            await TcpServerKeepsMultipleTicketsInOneSavedJob();
            await PrinterConnectionCheckAcceptsReadyStatusWithoutPrinting();
            await PrinterConnectionCheckHandlesPartialAndFailedReplies();
            await WireCapturePreservesTrafficAndReplaysJobBoundaries();
            await WireCaptureHandlesStatusOnlyAndConcurrentConnections();
            await CaptureFailureDoesNotInterruptReceipts();
            ReplayReadsReceiptJsonAndRejectsInvalidInputs();

            if (_failures == 0)
            {
                Console.WriteLine("All tests passed.");
                return 0;
            }

            Console.Error.WriteLine(_failures + " test(s) failed.");
            return 1;
        }

        private static void ParserCapturesTextStylesAndEvents()
        {
            var bytes = new byte[]
            {
                0x1B, 0x40,
                0x1B, 0x61, 0x01
            }
            .Concat(Encoding.ASCII.GetBytes("STORE"))
            .Concat(new byte[] { 0x0A, 0x1B, 0x45, 0x01 })
            .Concat(Encoding.ASCII.GetBytes("TOTAL $12.34"))
            .Concat(new byte[] { 0x0A, 0x1D, 0x21, 0x11 })
            .Concat(Encoding.ASCII.GetBytes("THANK YOU"))
            .Concat(new byte[] { 0x0A, 0x1D, 0x6B, 0x04 })
            .Concat(Encoding.ASCII.GetBytes("ABC123"))
            .Concat(new byte[] { 0x00, 0x1D, 0x56, 0x00 })
            .ToArray();

            var job = new EscPosParser().Parse(bytes, "127.0.0.1", 9100, "Test");

            Assert(job.Elements.Count >= 4, "parser creates lines and barcode element");
            Assert(job.Elements[0].Alignment == "Center", "alignment is captured");
            Assert(job.Elements[1].Spans[0].Style.Bold, "bold style span is captured");
            Assert(job.Elements[2].Spans[0].Style.WidthMultiplier == 2, "text scale width is captured");
            Assert(job.Events.Any(e => e.Type == "Barcode" && e.Data == "ABC123"), "barcode event is captured");
            Assert(job.Events.Any(e => e.Type == "Cut"), "cut event is captured");
            Assert(job.RawBytesBase64 == Convert.ToBase64String(bytes), "raw bytes are preserved");
        }

        private static string LineText(ReceiptJob job)
        {
            return string.Concat(job.Elements.Where(element => element.Type == "Line")
                .SelectMany(element => element.Spans).Select(span => span.Text));
        }

        private static void LanAddressDiscoveryRejectsUnusableAddresses()
        {
            foreach (var value in new[] { "0.0.0.0", "0.1.2.3", "127.0.0.1", "127.2.3.4", "169.254.2.3", "224.0.0.1", "255.255.255.255", "::1", "::ffff:192.168.1.2" })
                Assert(!LanAddressDiscovery.IsCandidate(IPAddress.Parse(value)), value + " is not offered as a Toast LAN destination");
            foreach (var value in new[] { "10.0.0.4", "172.16.1.2", "192.168.4.40", "169.253.1.2" })
                Assert(LanAddressDiscovery.IsCandidate(IPAddress.Parse(value)), value + " can be a LAN destination");
            Assert(!LanAddressDiscovery.IsCandidate(null), "missing network address is not offered");
        }

        private static async Task PrinterConnectionCheckAcceptsReadyStatusWithoutPrinting()
        {
            using (var server = new TcpPrinterServer())
            {
                var count = 0;
                server.JobReceived += (sender, job) => Interlocked.Increment(ref count);
                server.Start(IPAddress.Loopback, 0);
                await PrinterConnectionCheck.CheckAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
                await server.StopAsync();
                Assert(count == 0, "local handshake check succeeds without generating a ticket");
            }
        }

        private static async Task PrinterConnectionCheckHandlesPartialAndFailedReplies()
        {
            foreach (var scenario in new[] { "fragmented", "offline", "incomplete", "timeout", "cancelled" })
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var responder = Task.Run(async () =>
                {
                    using (var client = await listener.AcceptTcpClientAsync())
                    {
                        var stream = client.GetStream();
                        var probes = new byte[12];
                        var count = 0;
                        while (count < probes.Length)
                        {
                            var read = await stream.ReadAsync(probes, count, probes.Length - count);
                            if (read == 0) return;
                            count += read;
                        }
                        Assert(probes.SequenceEqual(new byte[] { 0x10, 4, 1, 0x10, 4, 2, 0x10, 4, 3, 0x10, 4, 4 }), "local check sends exactly the four Toast status probes");
                        if (scenario == "timeout" || scenario == "cancelled") { await Task.Delay(300); return; }
                        var response = scenario == "offline" ? new byte[] { 0x1A, 0x12, 0x12, 0x12 } :
                            scenario == "incomplete" ? new byte[] { 0x12, 0x12 } : new byte[] { 0x16, 0x12, 0x12, 0x12 };
                        for (var index = 0; index < response.Length; index++)
                        {
                            await stream.WriteAsync(response, index, 1);
                            await Task.Delay(5);
                        }
                    }
                });
                try
                {
                    using (var cancellation = new CancellationTokenSource())
                    {
                        if (scenario == "cancelled") cancellation.CancelAfter(100);
                        Exception failure = null;
                        try
                        {
                            await PrinterConnectionCheck.CheckAsync(IPAddress.Loopback, port, cancellation.Token,
                                scenario == "timeout" ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(2));
                        }
                        catch (Exception ex) { failure = ex; }
                        Assert(scenario == "fragmented" ? failure == null :
                            scenario == "offline" ? failure is InvalidDataException :
                            scenario == "incomplete" ? failure is EndOfStreamException :
                            scenario == "timeout" ? failure is TimeoutException : failure is OperationCanceledException,
                            "local check correctly handles " + scenario + " status replies");
                    }
                    await responder;
                }
                finally { listener.Stop(); }
            }
        }

        private static void ParserKeepsImagePayloadsOutOfTicketText()
        {
            // Includes apparent initialize and cut commands inside opaque image data.
            var payload = new byte[] { 0x58, 0x1B, 0x40, 0x1D, 0x56, 0x00 };
            foreach (var mode in new byte[] { 0, 1, 32, 33 })
            {
                var columns = mode < 32 ? payload.Length : payload.Length / 3;
                var image = new byte[] { 0x1B, 0x2A, mode, (byte)columns, 0 }.Concat(payload);
                CheckImage(image.ToArray(), "ESC * mode " + mode);
            }
            foreach (var mode in new byte[] { 0, 1, 2, 3, 48, 49, 50, 51 })
            {
                var image = new byte[] { 0x1D, 0x76, 0x30, mode, 2, 0, 3, 0 }.Concat(payload);
                CheckImage(image.ToArray(), "GS v 0 mode " + mode);
            }
            // Exercise a high dimension byte and a logo larger than the network read buffer.
            var largeImage = new byte[] { 0x1D, 0x76, 0x30, 0, 240, 0, 0, 1 }
                .Concat(Enumerable.Repeat((byte)0x58, 61440)).ToArray();
            CheckImage(largeImage, "60 KB raster logo");
            var wideImage = new byte[] { 0x1B, 0x2A, 33, 0, 1 }
                .Concat(Enumerable.Repeat((byte)0x58, 768)).ToArray();
            CheckImage(wideImage, "256-column bit image");
        }

        private static void CheckImage(byte[] image, string name)
        {
            var bytes = new byte[] { 0x1B, 0x45, 1 }.Concat(Encoding.ASCII.GetBytes("BEFORE"))
                .Concat(image).Concat(Encoding.ASCII.GetBytes("AFTER\n")).ToArray();
            var job = new EscPosParser().Parse(bytes, "", 0, "Test");
            Assert(LineText(job) == "BEFOREAFTER", name + " does not leak image bytes into text");
            Assert(job.Elements.Count(element => element.Type == "Image") == 1, name + " has an image placeholder");
            Assert(!job.Events.Any(e => e.Type == "Cut" || e.Name == "Initialize"), name + " does not interpret embedded commands");
            Assert(job.Elements.Where(e => e.Type == "Line").SelectMany(e => e.Spans).All(span => span.Style.Bold), name + " preserves text style");
            Assert(job.RawBytesBase64 == Convert.ToBase64String(bytes), name + " preserves original bytes");
            Assert(job.Diagnostics.Count == 0, name + " parses without diagnostics");
        }

        private static void ParserConsumesPositionAndCutParameters()
        {
            var positioned = new byte[] { 0x1B, 0x24, 0x70, 0, 0x1B, 0x5C, 0x89, 0xFF }
                .Concat(Encoding.ASCII.GetBytes("OK\n")).ToArray();
            var job = new EscPosParser().Parse(positioned, "", 0, "Test");
            Assert(LineText(job) == "OK", "absolute and relative position parameters do not become text");
            Assert(job.Events.Any(e => e.Name == "RelativePosition" && e.Data == "-119"), "relative positioning is signed");
            foreach (var mode in new byte[] { 0, 1, 48, 49, 65, 66, 97, 98, 103, 104 })
            {
                var cut = new byte[] { 0x1D, 0x56, mode };
                if (mode >= 65) cut = cut.Concat(new byte[] { 0x30 }).ToArray();
                var bytes = Encoding.ASCII.GetBytes("FIRST\n").Concat(cut)
                    .Concat(Encoding.ASCII.GetBytes("SECOND\n")).ToArray();
                job = new EscPosParser().Parse(bytes, "", 0, "Test");
                Assert(LineText(job) == "FIRSTSECOND", "cut mode " + mode + " consumes exactly its parameters");
                Assert(job.Events.Count(e => e.Type == "Cut") == 1, "cut mode " + mode + " records one cut");
                Assert(job.Tickets.Count == 2 && job.Tickets[0].CompletionReason == "Cut" && job.Tickets[1].CompletionReason == "EndOfJob", "cut mode " + mode + " separates the following ticket");
            }
        }

        private static void ParserRejectsIncompleteAndInvalidPayloads()
        {
            var commands = new[]
            {
                new byte[] { 0x1B, 0x24, 0x70, 0 },
                new byte[] { 0x1B, 0x5C, 0x70, 0 },
                new byte[] { 0x1B, 0x2A, 33, 1, 0, 0x58, 0x59, 0x5A },
                new byte[] { 0x1D, 0x76, 0x30, 0, 2, 0, 1, 0, 0x58, 0x59 },
                new byte[] { 0x1D, 0x56, 65, 0x30 }
            };
            foreach (var command in commands)
            {
                for (var length = 1; length < command.Length; length++)
                {
                    var bytes = Encoding.ASCII.GetBytes("KEEP\n").Concat(command.Take(length)).ToArray();
                    var job = new EscPosParser().Parse(bytes, "", 0, "Test");
                    Assert(LineText(job) == "KEEP" && job.Status == "CompletedWithErrors", "truncated " + BitConverter.ToString(command.Take(2).ToArray()) + " at " + length + " preserves text and reports an error");
                    Assert(!job.Events.Any(e => e.Type == "Image" || e.Type == "Cut"), "truncated command does not create a completed image or cut");
                }
            }
            var invalid = new[]
            {
                new byte[] { 0x1B, 0x2A, 2, 1, 0, 0x58 },
                new byte[] { 0x1D, 0x76, 0x30, 9, 1, 0, 1, 0, 0x58 },
                new byte[] { 0x1D, 0x56, 9, 0x58 },
                new byte[] { 0x1D, 0x76, 0x30, 0, 255, 255, 255, 255, 0x58 }
            };
            foreach (var bytes in invalid)
            {
                var job = new EscPosParser().Parse(bytes, "", 0, "Test");
                Assert(job.Status == "CompletedWithErrors" && LineText(job) == "", "invalid or oversized payload is diagnosed without leaking text or overflowing");
                Assert(job.RawBytesBase64 == Convert.ToBase64String(bytes), "invalid payload remains recoverable from raw bytes");
            }
        }

        private static string TicketText(ReceiptJob job, ReceiptTicket ticket)
        {
            return string.Concat(job.Elements.Skip(ticket.ElementStartIndex).Take(ticket.ElementCount)
                .Where(element => element.Type == "Line").SelectMany(element => element.Spans).Select(span => span.Text));
        }

        private static void ParserSeparatesTicketBurstsWithoutLosingTheJob()
        {
            var segments = Enumerable.Range(1, 9).Select(number =>
                new byte[] { 0x1B, 0x40, 0x1B, 0x45, (byte)(number % 2) }
                    .Concat(Encoding.ASCII.GetBytes("CHANGED 10:00\n*** Food ***\n#8\nITEM " + number + "\n"))
                    .Concat(number % 2 == 0 ? new byte[] { 0x1D, 0x56, 65, 0x30 } : new byte[] { 0x1D, 0x56, 0 })
                    .ToArray()).ToArray();
            var bytes = segments.SelectMany(segment => segment).ToArray();
            var parser = new EscPosParser();
            var job = parser.Parse(bytes, "10.0.0.61", 1234, "ConnectionClosed");
            Assert(job.Tickets.Count == 9, "nine-ticket change burst creates nine tickets in one job");
            var offset = 0;
            var elementIndex = 0;
            for (var index = 0; index < job.Tickets.Count; index++)
            {
                var ticket = job.Tickets[index];
                Assert(ticket.Number == index + 1 && ticket.StartOffset == offset && ticket.ByteCount == segments[index].Length, "ticket " + (index + 1) + " has exact source byte boundaries");
                Assert(bytes.Skip(ticket.StartOffset).Take(ticket.ByteCount).SequenceEqual(segments[index]), "ticket range recovers original commands and print data");
                Assert(ticket.ElementStartIndex == elementIndex && ticket.ElementCount == 4, "ticket content ranges preserve ordering without overlap");
                Assert(TicketText(job, ticket) == "CHANGED 10:00*** Food ***#8ITEM " + (index + 1), "ticket contains only its own item and headers");
                Assert(ticket.CompletionReason == "Cut", "ticket completed by cut is identified");
                Assert(job.Events.Count(e => e.Type == "Cut" && e.Offset >= ticket.StartOffset && e.Offset < ticket.StartOffset + ticket.ByteCount) == 1, "ticket event range contains its own cut");
                offset += ticket.ByteCount;
                elementIndex += ticket.ElementCount;
            }
            Assert(offset == bytes.Length && elementIndex == job.Elements.Count, "ticket ranges account for the complete burst");
            Assert(job.ByteCount == bytes.Length && job.RawBytesBase64 == Convert.ToBase64String(bytes), "full parent job and raw payload are retained");
            parser.Parse(Encoding.ASCII.GetBytes("ANOTHER JOB\n"), "", 0, "Test");
            Assert(job.Tickets.Count == 9 && TicketText(job, job.Tickets[8]).EndsWith("ITEM 9"), "later parsing does not mutate previous ticket ranges");
        }

        private static void ParserHandlesTicketBoundaryEdgeCases()
        {
            var parser = new EscPosParser();
            var bytes = new byte[] { 0x1D, 0x56, 0, 0x1B, 0x45, 1 }
                .Concat(Encoding.ASCII.GetBytes("FIRST"))
                .Concat(new byte[] { 0x1B, 0x69, 0x1D, 0x56, 0 })
                .Concat(Encoding.ASCII.GetBytes("SECOND"))
                .Concat(new byte[] { 0x1B, 0x6D, 0x0A, 0x1B, 0x40 }).ToArray();
            var job = parser.Parse(bytes, "", 0, "Test");
            Assert(job.Tickets.Count == 2, "leading/repeated cuts and trailing reset do not create phantom tickets");
            Assert(TicketText(job, job.Tickets[0]) == "FIRST" && TicketText(job, job.Tickets[1]) == "SECOND", "legacy cuts flush text even without line feeds");
            Assert(job.Elements.SelectMany(element => element.Spans).All(span => span.Style.Bold), "cut boundaries preserve printer style until reset");
            job = parser.Parse(new byte[] { 0x1B, 0x40, 0x1D, 0x56, 0 }, "", 0, "Test");
            Assert(job.Tickets.Count == 0, "command-only jobs have no printed tickets");
            job = parser.Parse(new byte[0], "", 0, "Test");
            Assert(job.Tickets.Count == 0, "empty input has no tickets");

            bytes = Encoding.ASCII.GetBytes("COMPLETE\n").Concat(new byte[] { 0x1D, 0x56, 0 })
                .Concat(Encoding.ASCII.GetBytes("UNFINISHED")).Concat(new byte[] { 0x1D, 0x56, 65 }).ToArray();
            job = parser.Parse(bytes, "", 0, "ConnectionError");
            Assert(job.Tickets.Count == 2 && job.Tickets[1].CompletionReason == "EndOfJob", "incomplete final cut retains trailing content as a final ticket");
            Assert(TicketText(job, job.Tickets[1]) == "UNFINISHED" && job.Status == "CompletedWithErrors", "incomplete final ticket preserves text and job diagnostics");
            var last = job.Tickets[1];
            Assert(job.Diagnostics.Any(d => d.Offset >= last.StartOffset && d.Offset < last.StartOffset + last.ByteCount), "final ticket range includes its malformed cut diagnostic");

            bytes = new byte[] { 0x1D, 0x6B, 73, 3, 0x1D, 0x56, 0, 0x1D, 0x56, 0 };
            job = parser.Parse(bytes, "", 0, "Test");
            Assert(job.Tickets.Count == 1 && job.Elements[0].Type == "Barcode", "cut bytes in barcode data do not split a ticket");
            bytes = new byte[] { 0x1D, 0x76, 0x30, 0, 3, 0, 1, 0, 0x1D, 0x56, 0, 0x1D, 0x56, 0 };
            job = parser.Parse(bytes, "", 0, "Test");
            Assert(job.Tickets.Count == 1 && job.Elements[0].Type == "Image", "image-only ticket counts once and embedded cut bytes do not split it");
            bytes = new byte[] { 0x1D, 0x28, 0x6B, 6, 0, 49, 80, 48, 0x1D, 0x56, 0, 0x1D, 0x56, 0 };
            job = parser.Parse(bytes, "", 0, "Test");
            Assert(job.Tickets.Count == 1 && job.Elements[0].Type == "QrCode", "cut bytes inside QR data do not split a ticket");
            bytes = Encoding.ASCII.GetBytes("ONE").Concat(new byte[] { 0x1B, 0x40 }).Concat(Encoding.ASCII.GetBytes("TICKET")).ToArray();
            job = parser.Parse(bytes, "", 0, "Test");
            Assert(job.Tickets.Count == 1 && TicketText(job, job.Tickets[0]) == "ONETICKET", "initialize commands alone do not split tickets");
        }

        private static async Task TcpServerKeepsMultipleTicketsInOneSavedJob()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EscPosTicketTests", Guid.NewGuid().ToString("N"));
            var writer = new JsonJobWriter(directory);
            using (var server = new TcpPrinterServer())
            {
                var saved = new TaskCompletionSource<ReceiptJob>(TaskCreationOptions.RunContinuationsAsynchronously);
                var jobs = 0;
                server.JobReceived += (sender, job) => { writer.Save(job); Interlocked.Increment(ref jobs); saved.TrySetResult(job); };
                server.Start(IPAddress.Loopback, 0);
                var bytes = Encoding.ASCII.GetBytes("SEAT ONE\n").Concat(new byte[] { 0x1D, 0x56, 65, 0x30 })
                    .Concat(Encoding.ASCII.GetBytes("SEAT TWO\n")).Concat(new byte[] { 0x1D, 0x56, 0 }).ToArray();
                using (var client = new TcpClient())
                {
                    await client.ConnectAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
                    await CheckOnline(client.GetStream());
                    // Fragment both the cut command and the text across network writes.
                    for (var index = 0; index < bytes.Length; index++)
                        await client.GetStream().WriteAsync(bytes, index, 1);
                }
                if (await Task.WhenAny(saved.Task, Task.Delay(5000)) != saved.Task)
                {
                    Assert(false, "multi-ticket connection is saved");
                    return;
                }
                var result = await saved.Task;
                await server.StopAsync();
                Assert(jobs == 1 && Directory.GetFiles(directory, "*.json").Length == 1, "multiple tickets produce one parent job and one JSON file");
                using (var document = JsonDocument.Parse(File.ReadAllText(result.SavedJsonPath)))
                {
                    var root = document.RootElement;
                    Assert(root.GetProperty("Tickets").GetArrayLength() == 2, "JSON stores separate ticket metadata");
                    Assert(root.GetProperty("RawBytesBase64").GetString() == Convert.ToBase64String(bytes), "multi-ticket JSON preserves full print payload");
                    Assert(root.GetProperty("Elements").GetArrayLength() == 2 && root.GetProperty("SchemaVersion").GetString() == "1.0", "aggregate receipt fields stay compatible");
                    var restored = JsonSerializer.Deserialize<ReceiptJob>(root.GetRawText());
                    Assert(TicketText(restored, restored.Tickets[0]) == "SEAT ONE" && TicketText(restored, restored.Tickets[1]) == "SEAT TWO", "JSON round trip keeps ticket content ranges usable");
                }
            }
        }

        private static async Task TcpServerWaitsForSavingOnStop()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EscPosShutdownTests", Guid.NewGuid().ToString("N"));
            var writer = new JsonJobWriter(directory);
            using (var releaseSave = new ManualResetEventSlim())
            using (var server = new TcpPrinterServer())
            using (var client = new TcpClient())
            {
                var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var saving = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                ReceiptJob saved = null;
                server.StatusChanged += (sender, message) => { if (message.Contains("bytes from")) received.TrySetResult(true); };
                server.JobReceived += (sender, job) =>
                {
                    saving.TrySetResult(true);
                    if (!releaseSave.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release saving.");
                    writer.Save(job);
                    saved = job;
                };
                server.Start(IPAddress.Loopback, 0);
                await client.ConnectAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
                var bytes = Encoding.ASCII.GetBytes("SAVE BEFORE STOP\n");
                await client.GetStream().WriteAsync(bytes, 0, bytes.Length);
                Assert(await Task.WhenAny(received.Task, Task.Delay(5000)) == received.Task, "shutdown test receives buffered data");
                var stop = server.StopAsync();
                try
                {
                    Assert(await Task.WhenAny(saving.Task, Task.Delay(5000)) == saving.Task, "shutdown starts saving pending capture");
                    Assert(!stop.IsCompleted, "stop waits while persistence is blocked");
                    Assert(ReferenceEquals(stop, server.StopAsync()), "repeated stop awaits the same drain");
                }
                finally { releaseSave.Set(); }
                Assert(await Task.WhenAny(stop, Task.Delay(5000)) == stop, "stop finishes after saving is released");
                await stop;
                Assert(saved != null && File.Exists(saved.SavedJsonPath), "JSON exists before stop returns without a UI callback");
                Assert(saved != null && saved.RawBytesBase64 == Convert.ToBase64String(bytes), "shutdown save retains all buffered bytes");
                Assert(saved != null && saved.CompletionReason == "ListenerStopped", "shutdown save identifies listener stop");
            }
        }

        private static async Task TcpServerSavesConcurrentCapturesOnDispose()
        {
            var directory = Path.Combine(Path.GetTempPath(), "EscPosShutdownTests", Guid.NewGuid().ToString("N"));
            var writer = new JsonJobWriter(directory);
            var received = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var count = 0;
            var saved = new System.Collections.Concurrent.ConcurrentQueue<ReceiptJob>();
            using (var server = new TcpPrinterServer())
            {
                var clients = new TcpClient[4];
                server.StatusChanged += (sender, message) =>
                {
                    if (message.Contains("bytes from") && Interlocked.Increment(ref count) == clients.Length) received.TrySetResult(true);
                };
                server.JobReceived += (sender, job) => { writer.Save(job); saved.Enqueue(job); };
                server.Start(IPAddress.Loopback, 0);
                try
                {
                    for (var index = 0; index < clients.Length; index++)
                    {
                        clients[index] = new TcpClient();
                        await clients[index].ConnectAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
                        var bytes = Encoding.ASCII.GetBytes("QUEUED ORDER " + index + "\n");
                        await clients[index].GetStream().WriteAsync(bytes, 0, bytes.Length);
                    }
                    Assert(await Task.WhenAny(received.Task, Task.Delay(5000)) == received.Task, "four concurrent captures are buffered");
                    server.Dispose();
                    Assert(saved.Count == clients.Length, "dispose waits for every concurrent capture to save");
                    Assert(saved.All(job => File.Exists(job.SavedJsonPath)), "every capture is on disk when dispose returns");
                    Assert(saved.Select(job => job.SavedJsonPath).Distinct().Count() == clients.Length, "concurrent shutdown captures use distinct filenames");
                    Assert(saved.Select(LineText).OrderBy(text => text).SequenceEqual(Enumerable.Range(0, 4).Select(index => "QUEUED ORDER " + index)), "shutdown keeps concurrent ticket contents separate");
                }
                finally { foreach (var client in clients) client?.Dispose(); }
            }
        }

        private static void JsonWriterPersistsStableSchemaAndRawBytes()
        {
            var dir = Path.Combine(Path.GetTempPath(), "EscPosJsonTests", Guid.NewGuid().ToString("N"));
            var bytes = Encoding.ASCII.GetBytes("A\n");
            var job = new EscPosParser().Parse(bytes, "10.0.0.5", 12345, "ConnectionClosed");
            var path = new JsonJobWriter(dir).Save(job);

            Assert(File.Exists(path), "json file exists");
            using (var doc = JsonDocument.Parse(File.ReadAllText(path)))
            {
                var root = doc.RootElement;
                Assert(root.GetProperty("SchemaVersion").GetString() == "1.0", "schema version is serialized");
                Assert(root.GetProperty("SourceAddress").GetString() == "10.0.0.5", "source metadata is serialized");
                Assert(root.GetProperty("RawBytesBase64").GetString() == Convert.ToBase64String(bytes), "raw base64 is serialized");
                Assert(root.GetProperty("Elements").GetArrayLength() == 1, "receipt elements are serialized");
                Assert(root.GetProperty("SavedJsonPath").GetString() == path, "saved json path is serialized");
            }
        }

        private static void ParserKeepsPreviouslyReturnedJobs()
        {
            var parser = new EscPosParser();
            var first = parser.Parse(Encoding.ASCII.GetBytes("FIRST\n"), "", 0, "Test");
            parser.Parse(Encoding.ASCII.GetBytes("SECOND\n"), "", 0, "Test");
            Assert(first.Elements[0].Spans[0].Text == "FIRST", "later parsing does not change a previous receipt");
        }

        private static async Task TcpServerPublishesWhileConnectionStaysOpen()
        {
            using (var server = new TcpPrinterServer())
            using (var client = new TcpClient())
            {
                var jobs = new System.Collections.Concurrent.ConcurrentQueue<ReceiptJob>();
                var activity = new System.Collections.Concurrent.ConcurrentQueue<string>();
                server.JobReceived += (sender, job) => jobs.Enqueue(job);
                server.StatusChanged += (sender, message) => activity.Enqueue(message);
                server.Start(IPAddress.Loopback, 0);
                await client.ConnectAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
                var stream = client.GetStream();

                var firstBytes = Encoding.ASCII.GetBytes("ORDER 101\n");
                await stream.WriteAsync(firstBytes, 0, 4);
                await Task.Delay(100);
                await stream.WriteAsync(firstBytes, 4, firstBytes.Length - 4);

                // Keep polling as a POS can do while its printer socket remains open.
                for (var index = 0; index < 30 && jobs.IsEmpty; index++)
                {
                    await CheckOnline(stream);
                    await Task.Delay(100);
                }

                ReceiptJob first;
                Assert(jobs.TryDequeue(out first), "persistent connection publishes without waiting for disconnect, even with status polling");
                if (first == null) return;
                Assert(first.RawBytesBase64 == Convert.ToBase64String(firstBytes), "fragmented order is preserved exactly");
                Assert(first.CompletionReason == "IdleTimeout", "persistent job records the idle completion reason");
                var output = Path.Combine(Path.GetTempPath(), "EscPosPersistentTests", Guid.NewGuid().ToString("N"));
                Assert(File.Exists(new JsonJobWriter(output).Save(first)), "persistent order can be logged before disconnect");

                var secondBytes = Encoding.ASCII.GetBytes("ORDER 102\n");
                await stream.WriteAsync(secondBytes, 0, secondBytes.Length);
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (jobs.IsEmpty && DateTime.UtcNow < deadline) await Task.Delay(50);
                ReceiptJob second;
                Assert(jobs.TryDequeue(out second), "same open connection accepts another order");
                if (second != null)
                    Assert(second.RawBytesBase64 == Convert.ToBase64String(secondBytes), "second order does not include the first order");
                Assert(first.Elements[0].Spans[0].Text == "ORDER 101", "first receipt remains intact after another order");
                Assert(activity.Any(message => message.Contains("Received") && message.Contains("bytes from")), "incoming bytes are visible in activity");

                await CheckOnline(stream);
                await Task.Delay(1800);
                Assert(jobs.IsEmpty, "status-only traffic does not create empty receipts");
                client.Close();
                await Task.Delay(200);
                Assert(jobs.IsEmpty, "disconnect does not duplicate completed receipts");
            }
        }

        private static async Task CheckOnline(NetworkStream stream)
        {
            var query = new byte[] { 0x10, 0x04, 1 };
            await stream.WriteAsync(query, 0, query.Length);
            var response = new byte[1];
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            {
                var length = await stream.ReadAsync(response, 0, 1, timeout.Token);
                Assert(length == 1 && response[0] == 0x12, "open connection still answers status queries");
            }
        }

        private static async Task TcpServerStopsAndRestartsWithoutLosingBufferedData()
        {
            using (var server = new TcpPrinterServer())
            using (var client = new TcpClient())
            {
                var receivedBytes = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var completion = new TaskCompletionSource<ReceiptJob>(TaskCreationOptions.RunContinuationsAsynchronously);
                server.StatusChanged += (sender, message) =>
                {
                    if (message.Contains("bytes from")) receivedBytes.TrySetResult(true);
                };
                server.JobReceived += (sender, job) => completion.TrySetResult(job);
                server.Start(IPAddress.Loopback, 0);
                await client.ConnectAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
                var bytes = Encoding.ASCII.GetBytes("BUFFERED ORDER\n");
                await client.GetStream().WriteAsync(bytes, 0, bytes.Length);
                if (await Task.WhenAny(receivedBytes.Task, Task.Delay(5000)) != receivedBytes.Task)
                {
                    Assert(false, "server receives bytes before stop");
                    return;
                }
                server.Stop();
                server.Start(IPAddress.Loopback, 0);
                var finished = await Task.WhenAny(completion.Task, Task.Delay(5000));
                Assert(finished == completion.Task, "stopping publishes buffered print data promptly");
                if (finished == completion.Task)
                {
                    var job = await completion.Task;
                    Assert(job.CompletionReason == "ListenerStopped", "stop completion reason is recorded");
                    Assert(job.RawBytesBase64 == Convert.ToBase64String(bytes), "stop preserves buffered order exactly");
                }
                using (var next = new TcpClient())
                {
                    await next.ConnectAsync(IPAddress.Loopback, server.LocalEndpoint.Port);
                    await CheckOnline(next.GetStream());
                }
            }
        }

        private static async Task TcpServerKeepsConcurrentClientsSeparate()
        {
            using (var server = new TcpPrinterServer())
            {
                var jobs = new System.Collections.Concurrent.ConcurrentQueue<ReceiptJob>();
                server.JobReceived += (sender, job) => jobs.Enqueue(job);
                server.Start(IPAddress.Loopback, 0);
                await Task.WhenAll(SendClosedOrder(server.LocalEndpoint.Port, "CLIENT A\n"),
                    SendClosedOrder(server.LocalEndpoint.Port, "CLIENT B\n"));
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (jobs.Count < 2 && DateTime.UtcNow < deadline) await Task.Delay(50);
                Assert(jobs.Count == 2, "two clients each produce a receipt");
                var texts = jobs.Select(job => string.Join("", job.Elements.SelectMany(element => element.Spans).Select(span => span.Text))).OrderBy(text => text).ToArray();
                Assert(texts.SequenceEqual(new[] { "CLIENT A", "CLIENT B" }), "concurrent receipt contents stay separate");
            }
        }

        private static async Task SendClosedOrder(int port, string text)
        {
            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port);
                var bytes = Encoding.ASCII.GetBytes(text);
                await client.GetStream().WriteAsync(bytes, 0, bytes.Length);
            }
        }

        private static async Task TcpServerReceivesRepresentativeJob()
        {
            using (var server = new TcpPrinterServer())
            {
                // The awaiting test disposes the listener; do not inline it inside JobReceived.
                var completion = new TaskCompletionSource<ReceiptJob>(TaskCreationOptions.RunContinuationsAsynchronously);
                server.JobReceived += (sender, job) => completion.TrySetResult(job);
                server.ListenerError += (sender, error) => completion.TrySetException(error);
                server.Start(IPAddress.Loopback, 0);
                var port = server.LocalEndpoint.Port;
                Assert(server.LocalEndpoint.Address.Equals(IPAddress.Loopback), "tcp server binds selected address");

                using (var client = new TcpClient())
                {
                    await client.ConnectAsync(IPAddress.Loopback, port);
                    var stream = client.GetStream();
                    var prefix = Encoding.ASCII.GetBytes("TCP ");
                    await stream.WriteAsync(prefix, 0, prefix.Length);

                    for (byte selector = 1; selector <= 4; selector++)
                    {
                        var dle = new byte[] { 0x10 };
                        var remainder = new byte[] { 0x04, selector };
                        await stream.WriteAsync(dle, 0, dle.Length);
                        await stream.FlushAsync();
                        await Task.Delay(25);
                        await stream.WriteAsync(remainder, 0, remainder.Length);
                        await stream.FlushAsync();

                        var response = new byte[1];
                        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                        {
                            var responseLength = await stream.ReadAsync(response, 0, response.Length, timeout.Token);
                            Assert(responseLength == 1 && response[0] == 0x12, "tcp status query " + selector + " reports online and ready");
                        }
                    }

                    var suffix = Encoding.ASCII.GetBytes("TEST\n");
                    await stream.WriteAsync(suffix, 0, suffix.Length);
                }

                var finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(5)));
                Assert(finished == completion.Task, "tcp server receives a job");
                if (finished == completion.Task)
                {
                    var job = await completion.Task;
                    Assert(job.Elements[0].Spans[0].Text == "TCP TEST", "tcp job content is parsed");
                    Assert(job.RawBytesBase64 == Convert.ToBase64String(Encoding.ASCII.GetBytes("TCP TEST\n")), "status queries are excluded from receipt data");
                }
            }
        }

        private static void BindAddressParserValidatesConfiguredAddress()
        {
            Assert(BindAddressParser.Parse("all").Equals(IPAddress.Any), "all maps to IPv4 any");
            Assert(BindAddressParser.Parse("*").Equals(IPAddress.Any), "star maps to IPv4 any");
            Assert(BindAddressParser.Parse("::").Equals(IPAddress.IPv6Any), "IPv6 any is accepted");
            Assert(BindAddressParser.Parse("127.0.0.1").Equals(IPAddress.Loopback), "specific IPv4 is accepted");
            Assert(BindAddressParser.Parse("::1").Equals(IPAddress.IPv6Loopback), "specific IPv6 is accepted");

            var failed = false;
            try
            {
                BindAddressParser.Parse("not an address");
            }
            catch (FormatException)
            {
                failed = true;
            }
            Assert(failed, "invalid bind address is rejected");
        }

        private static void Assert(bool condition, string name)
        {
            if (condition)
            {
                Console.WriteLine("PASS " + name);
            }
            else
            {
                _failures++;
                Console.Error.WriteLine("FAIL " + name);
            }
        }
    }
}
