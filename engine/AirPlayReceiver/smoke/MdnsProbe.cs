using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace PhoneAudioBridge.AirPlay.Smoke;

/// <summary>A DNS record parsed from an mDNS reply. Only used by the smoke test.</summary>
internal sealed record DnsRecord(string Section, string Name, ushort Type, ushort Class, uint Ttl, string Data)
{
    public string TypeName => Type switch
    {
        1 => "A",
        12 => "PTR",
        16 => "TXT",
        33 => "SRV",
        _ => Type.ToString(),
    };

    public string Key => $"{Name}|{Type}|{Data}";
}

/// <summary>
/// Minimal multicast DNS browser used to prove that the receiver is advertised on
/// the network. It sends standard DNS PTR questions ("_raop._tcp.local" etc.) to
/// 224.0.0.251:5353 with the unicast-response bit set, then parses the replies.
/// This is test-only code; the product itself never speaks mDNS (Bonjour does).
/// </summary>
internal static class MdnsProbe
{
    private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");

    public static (List<DnsRecord> Records, List<string> Diagnostics) Query(IReadOnlyList<string> names, int timeoutMs = 2500)
    {
        var records = new List<DnsRecord>();
        var diagnostics = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
        socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
        socket.Bind(new IPEndPoint(IPAddress.Any, 0));

        var interfaces = new List<(string Name, IPAddress Address)>();
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            UnicastIPAddressInformation? unicast = ni.GetIPProperties().UnicastAddresses
                .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (unicast is null || IPAddress.IsLoopback(unicast.Address)) continue;
            if (!ni.SupportsMulticast)
            {
                diagnostics.Add($"skip {ni.Name} ({unicast.Address}): no multicast support");
                continue;
            }
            interfaces.Add((ni.Name, unicast.Address));
        }
        diagnostics.Add("send interfaces: " + string.Join(", ", interfaces.Select(i => $"{i.Name}={i.Address}")));

        void SendAll()
        {
            foreach ((string name, IPAddress address) in interfaces)
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, address.GetAddressBytes());
                    foreach (string queryName in names)
                    {
                        socket.SendTo(BuildQuery(queryName), new IPEndPoint(Group, 5353));
                    }
                }
                catch (Exception ex)
                {
                    diagnostics.Add($"send via {address} failed: {ex.Message}");
                }
            }
        }

        SendAll();
        diagnostics.Add($"sent {names.Count} PTR question(s) per interface");

        byte[] buffer = new byte[9000];
        long start = Environment.TickCount64;
        bool resent = false;
        socket.ReceiveTimeout = 250;
        while (Environment.TickCount64 - start < timeoutMs)
        {
            try
            {
                EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                int received = socket.ReceiveFrom(buffer, ref remote);
                List<DnsRecord> parsed = ParseMessage(buffer.AsSpan(0, received));
                foreach (DnsRecord record in parsed)
                {
                    if (seen.Add(record.Key)) records.Add(record);
                }
                diagnostics.Add($"received {received} bytes from {remote} ({parsed.Count} records)");
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.TimedOut or SocketError.WouldBlock)
            {
                if (!resent && Environment.TickCount64 - start >= 700)
                {
                    resent = true;
                    SendAll();
                    diagnostics.Add("re-sent questions");
                }
            }
            catch (Exception ex)
            {
                diagnostics.Add("receive failed: " + ex.Message);
                break;
            }
        }

        return (records, diagnostics);
    }

    public static bool TryGetPort(DnsRecord srv, out int port)
    {
        port = 0;
        const string marker = "port=";
        int at = srv.Data.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) return false;
        int end = srv.Data.IndexOf(' ', at);
        string text = end < 0 ? srv.Data[(at + marker.Length)..] : srv.Data[(at + marker.Length)..end];
        return int.TryParse(text, out port);
    }

    private static byte[] BuildQuery(string name)
    {
        var bytes = new List<byte>(32);
        // Header: ID 0, flags 0, QDCOUNT 1, AN/NS/AR 0.
        bytes.AddRange(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 });
        foreach (string label in name.TrimEnd('.').Split('.'))
        {
            byte[] encoded = Encoding.ASCII.GetBytes(label);
            bytes.Add((byte)encoded.Length);
            bytes.AddRange(encoded);
        }
        bytes.Add(0);
        bytes.AddRange(new byte[] { 0, 12, 0x80, 0x01 }); // QTYPE PTR, QCLASS IN | unicast-response bit
        return bytes.ToArray();
    }

    private static List<DnsRecord> ParseMessage(ReadOnlySpan<byte> message)
    {
        var results = new List<DnsRecord>();
        if (message.Length < 12) return results;

        int questionCount = U16(message, 4);
        int[] counts = { U16(message, 6), U16(message, 8), U16(message, 10) };
        string[] sections = { "answer", "authority", "additional" };
        int offset = 12;

        for (int i = 0; i < questionCount && offset < message.Length; i++)
        {
            SkipName(message, ref offset);
            offset += 4;
        }

        for (int section = 0; section < 3; section++)
        {
            for (int i = 0; i < counts[section]; i++)
            {
                if (offset >= message.Length) return results;
                string name = ReadName(message, ref offset);
                if (offset + 10 > message.Length) return results;

                ushort type = U16(message, offset);
                ushort @class = U16(message, offset + 2);
                uint ttl = ((uint)U16(message, offset + 4) << 16) | U16(message, offset + 6);
                ushort rdlength = U16(message, offset + 8);
                offset += 10;
                int rdata = offset;
                if (rdata + rdlength > message.Length) return results;

                string data;
                switch (type)
                {
                    case 12: // PTR
                    {
                        int position = rdata;
                        data = ReadName(message, ref position);
                        break;
                    }
                    case 16: // TXT
                        data = ParseTxt(message.Slice(rdata, rdlength));
                        break;
                    case 33: // SRV
                    {
                        ushort priority = U16(message, rdata);
                        ushort weight = U16(message, rdata + 2);
                        ushort port = U16(message, rdata + 4);
                        int position = rdata + 6;
                        string target = ReadName(message, ref position);
                        data = $"priority={priority} weight={weight} port={port} target={target}";
                        break;
                    }
                    case 1: // A
                        data = rdlength == 4
                            ? new IPAddress(message.Slice(rdata, 4).ToArray()).ToString()
                            : Convert.ToHexString(message.Slice(rdata, Math.Min((int)rdlength, 16)));
                        break;
                    default:
                        data = Convert.ToHexString(message.Slice(rdata, Math.Min((int)rdlength, 24))).ToLowerInvariant();
                        break;
                }

                results.Add(new DnsRecord(sections[section], name, type, @class, ttl, data));
                offset = rdata + rdlength;
            }
        }

        return results;
    }

    private static string ParseTxt(ReadOnlySpan<byte> data)
    {
        var parts = new List<string>();
        int i = 0;
        while (i < data.Length)
        {
            int length = data[i++];
            if (i + length > data.Length) break;
            parts.Add(Encoding.UTF8.GetString(data.Slice(i, length)));
            i += length;
        }
        return string.Join(" | ", parts);
    }

    private static void SkipName(ReadOnlySpan<byte> message, ref int offset)
    {
        int position = offset;
        while (position < message.Length)
        {
            byte length = message[position];
            if (length == 0)
            {
                position++;
                break;
            }
            if ((length & 0xC0) == 0xC0)
            {
                position += 2;
                break;
            }
            position += 1 + length;
        }
        offset = position;
    }

    private static string ReadName(ReadOnlySpan<byte> message, ref int offset)
    {
        var labels = new List<string>();
        int position = offset;
        bool jumped = false;
        int jumps = 0;
        while (position < message.Length)
        {
            byte length = message[position];
            if (length == 0)
            {
                position++;
                break;
            }
            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= message.Length) break;
                int target = ((length & 0x3F) << 8) | message[position + 1];
                if (!jumped)
                {
                    offset = position + 2;
                    jumped = true;
                }
                position = target;
                if (++jumps > 32) break;
                continue;
            }
            position++;
            if (position + length > message.Length) break;
            labels.Add(Encoding.UTF8.GetString(message.Slice(position, length)));
            position += length;
        }
        if (!jumped) offset = position;
        return string.Join(".", labels);
    }

    private static ushort U16(ReadOnlySpan<byte> buffer, int offset) =>
        (ushort)((buffer[offset] << 8) | buffer[offset + 1]);
}
