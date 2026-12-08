using VlanManager.Core.Models;
using VlanManager.Core.Services;

namespace VlanManager.Core.Tests;

public class ValidationTests
{
    [Theory]
    [InlineData("192.168.10.5", 24, true)]
    [InlineData("10.0.0.0", 31, true)]
    [InlineData("10.0.0.1", 32, true)]
    [InlineData("192.168.10.0", 24, false)]   // network address
    [InlineData("192.168.10.255", 24, false)] // broadcast address
    [InlineData("192.168.11.255", 23, false)]
    [InlineData("192.168.10.255", 22, true)]  // ordinary host in a /22
    [InlineData("127.0.0.1", 8, false)]
    [InlineData("224.0.0.1", 24, false)]
    [InlineData("10.1", 8, false)]            // IPAddress.Parse would accept this
    [InlineData("010.0.0.1", 8, false)]       // and read this as octal
    [InlineData("256.0.0.1", 8, false)]
    [InlineData("10.0.0.1", 33, false)]
    public void Address(string ip, int prefix, bool valid) => Assert.Equal(valid, Validation.CheckAddress(ip, prefix) is null);

    [Theory]
    [InlineData("24", 24)]
    [InlineData("/16", 16)]
    [InlineData("255.255.255.192", 26)]
    [InlineData("255.255.255.255", 32)]
    [InlineData("255.0.255.0", null)]
    [InlineData("0", null)]
    [InlineData("abc", null)]
    public void Prefix(string text, int? expected) => Assert.Equal(expected, Validation.TryParsePrefix(text, out var p) ? p : null);

    [Theory]
    [InlineData("VLAN 10 - Management", true)]
    [InlineData("إدارة", true)]
    [InlineData("VLAN *", false)]
    [InlineData("a[b]", false)]
    [InlineData(" x", false)]
    [InlineData("", false)]
    public void Label(string label, bool valid) => Assert.Equal(valid, Validation.CheckLabel(label) is null);

    [Theory]
    [InlineData("445", "445")]
    [InlineData(" 80, 443,80 ", "80,443")]
    [InlineData("8000-8100", "8000-8100")]
    [InlineData("0", null)]
    [InlineData("70000", null)]
    [InlineData("9-5", null)]
    [InlineData("1-2-3", null)]
    [InlineData("", null)]
    public void Ports(string text, string? expected) => Assert.Equal(expected, Validation.CheckPorts(text, out var n) is null ? n : null);

    [Theory]
    [InlineData("02:1A:2B:3C:4D:5E", "02:1A:2B:3C:4D:5E")]
    [InlineData(" 02-1a-2b-3c-4d-5e ", "02:1A:2B:3C:4D:5E")]
    [InlineData("021a2b3c4d5e", "02:1A:2B:3C:4D:5E")]
    [InlineData("02:1A-2B:3C-4D:5E", null)]
    [InlineData("02:1A:2B:3C:4D", null)]
    [InlineData("02:1A:2B:3C:4D:5G", null)]
    [InlineData("03:1A:2B:3C:4D:5E", null)] // multicast
    [InlineData("FFFFFFFFFFFF", null)]
    [InlineData("000000000000", null)]
    [InlineData("", null)]
    public void Mac(string text, string? expected) => Assert.Equal(expected, Validation.CheckMac(text, out var mac) is null ? mac : null);

    [Fact]
    public void Random_macs_are_valid_and_locally_administered()
    {
        for (var i = 0; i < 200; i++)
        {
            var mac = Validation.RandomMac();
            Assert.Null(Validation.CheckMac(mac, out _));
            Assert.Contains(mac[1], "26AE");
        }
    }

    [Theory]
    [InlineData(true, "1.1.1.1", "8.8.8.8")]
    [InlineData(true, "127.0.0.1")]
    [InlineData(true)]
    [InlineData(false, "1.1.1.1", "1.1.1.1")]
    [InlineData(false, "0.0.0.0")]
    [InlineData(false, "dns.google")]
    public void Dns(bool valid, params string[] servers) => Assert.Equal(valid, Validation.CheckDns(servers) is null);

    [Fact]
    public void Gateway_must_be_in_a_subnet_and_not_be_the_adapter()
    {
        Ipv4Assignment[] own = [new("10.0.10.5", 24)];
        Assert.Null(Validation.CheckGateway("10.0.10.1", own));
        Assert.NotNull(Validation.CheckGateway("10.0.11.1", own));
        Assert.NotNull(Validation.CheckGateway("10.0.10.5", own));
        Assert.NotNull(Validation.CheckGateway("10.0.10.255", own));
    }

    [Fact]
    public void Bulk_import_reads_every_format_and_reports_bad_lines_by_number()
    {
        var r = BulkImportParser.Parse("# servers\r\n10.0.0.5/24 10.0.0.1\r\n10.0.1.5, 255.255.255.0, 10.0.1.1\n\n10.0.2.5\t16\n10.0.0.5/24\nnope/24\n10.9.9.9\n10.0.3.5/24 10.0.4.1");
        Assert.Equal(["10.0.0.5/24", "10.0.1.5/24", "10.0.2.5/16"], r.Addresses.Select(a => a.ToString()));
        Assert.Equal(["10.0.0.1", "10.0.1.1"], r.Gateways);
        Assert.Equal(["Line 6", "Line 7", "Line 8", "Line 9"], r.Errors.Select(e => "Line " + System.Text.RegularExpressions.Regex.Match(e, @"\d+").Value));
    }
}
