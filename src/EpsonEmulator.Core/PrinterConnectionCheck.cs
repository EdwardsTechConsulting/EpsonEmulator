using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace EpsonEmulator.Core
{
    public static class PrinterConnectionCheck
    {
        public static async Task CheckAsync(IPAddress address, int port, CancellationToken cancellationToken = default,
            TimeSpan? timeout = null)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            using (var client = new TcpClient(address.AddressFamily))
            {
                deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(3));
                using (deadline.Token.Register(() => client.Dispose()))
                {
                    try
                    {
                        await client.ConnectAsync(address, port).ConfigureAwait(false);
                        var stream = client.GetStream();
                        var probes = new byte[] { 0x10, 4, 1, 0x10, 4, 2, 0x10, 4, 3, 0x10, 4, 4 };
                        await stream.WriteAsync(probes, 0, probes.Length, deadline.Token).ConfigureAwait(false);
                        var replies = new byte[4];
                        var count = 0;
                        while (count < replies.Length)
                        {
                            var read = await stream.ReadAsync(replies, count, replies.Length - count, deadline.Token).ConfigureAwait(false);
                            if (read == 0) throw new EndOfStreamException("The listener closed before replying to all four status probes.");
                            count += read;
                        }
                        if ((replies[0] != 0x12 && replies[0] != 0x16) || replies[1] != 0x12 || replies[2] != 0x12 || replies[3] != 0x12)
                            throw new InvalidDataException("The listener did not report online, error-free, and paper-present status: " + BitConverter.ToString(replies));
                    }
                    catch (Exception) when (deadline.IsCancellationRequested)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        throw new TimeoutException("The local listener did not complete all four status replies in time.");
                    }
                }
            }
        }
    }
}
