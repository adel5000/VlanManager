using System.Net;
using System.Runtime.InteropServices;
using VlanManager.Core.Models;

namespace VlanManager.Core.Services;

/// <summary>
/// The Windows call behind "ping -S". .NET's own Ping cannot choose a source address, and the text ping.exe prints
/// changes with the language of Windows.
/// </summary>
internal static class Icmp
{
    private static readonly byte[] Payload = [.. "abcdefghijklmnopqrstuvwabcdefghi"u8];

    /// <summary>Blocks until a reply or the timeout. A null source lets Windows choose one.</summary>
    public static EchoAnswer Send(string target, string? source, int timeoutMs)
    {
        var handle = IcmpCreateFile();
        if (handle == new IntPtr(-1)) return new EchoAnswer((uint)Marshal.GetLastPInvokeError());
        // Room for the reply, the echoed data, an ICMP error and the status block Windows keeps at the end.
        var size = Marshal.SizeOf<EchoReply>() + Payload.Length + 8 + 2 * IntPtr.Size;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            var replies = IcmpSendEcho2Ex(handle, 0, 0, 0, ToNumber(source ?? "0.0.0.0"), ToNumber(target), Payload, (ushort)Payload.Length, 0, buffer, (uint)size, (uint)timeoutMs);
            if (replies == 0) return new EchoAnswer(Marshal.GetLastPInvokeError() is var error and not 0 ? (uint)error : 11050);
            var reply = Marshal.PtrToStructure<EchoReply>(buffer);
            return new EchoAnswer(reply.Status, reply.RoundTripTime, reply.Ttl);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            IcmpCloseHandle(handle);
        }
    }

    private static uint ToNumber(string address) => BitConverter.ToUInt32(IPAddress.Parse(address).GetAddressBytes());

    /// <summary>ICMP_ECHO_REPLY with its IP_OPTION_INFORMATION written out.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct EchoReply
    {
        public uint Address, Status, RoundTripTime;
        public ushort DataSize, Reserved;
        public IntPtr Data;
        public byte Ttl, Tos, Flags, OptionsSize;
        public IntPtr OptionsData;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern IntPtr IcmpCreateFile();

    [DllImport("iphlpapi.dll")]
    private static extern bool IcmpCloseHandle(IntPtr handle);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint IcmpSendEcho2Ex(IntPtr handle, IntPtr signal, IntPtr callback, IntPtr context, uint source, uint target,
        byte[] data, ushort dataSize, IntPtr options, IntPtr reply, uint replySize, uint timeout);
}
