using System.Net;
using LogMonitor.Core.Repositories;
using LogMonitor.Core.Services;

namespace LogMonitor.Tests;

public class NetworkUtilTests
{
    [Theory]
    [InlineData("192.168.1.0/24", "192.168.1.0", 24)]
    [InlineData("192.168.1.55/24", "192.168.1.0", 24)]
    [InlineData("10.0.0.0/8", "10.0.0.0", 8)]
    [InlineData("172.16.5.9/20", "172.16.0.0", 20)]
    public void TryParseCidr_ネットワークアドレスへ丸める(string input, string expectedNetwork, int expectedPrefix)
    {
        Assert.True(NetworkUtil.TryParseCidr(input, out var network, out var prefix));
        Assert.Equal(expectedNetwork, network.ToString());
        Assert.Equal(expectedPrefix, prefix);
    }

    [Theory]
    [InlineData("192.168.1.0")]
    [InlineData("192.168.1.0/33")]
    [InlineData("192.168.1.0/abc")]
    [InlineData("not-an-ip/24")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParseCidr_不正な入力は失敗する(string? input)
        => Assert.False(NetworkUtil.TryParseCidr(input, out _, out _));

    [Theory]
    [InlineData("255.255.255.0", 24)]
    [InlineData("255.255.0.0", 16)]
    [InlineData("255.255.255.252", 30)]
    [InlineData("255.255.240.0", 20)]
    public void MaskToPrefixLength_マスクをプレフィックス長へ変換する(string mask, int expected)
        => Assert.Equal(expected, NetworkUtil.MaskToPrefixLength(IPAddress.Parse(mask)));

    [Fact]
    public void ExpandHosts_24ビットは254件を返す()
    {
        var hosts = NetworkUtil.ExpandHosts("192.168.1.0/24");

        Assert.Equal(254, hosts.Count);
        Assert.Equal("192.168.1.1", hosts[0].ToString());
        Assert.Equal("192.168.1.254", hosts[^1].ToString());
    }

    [Fact]
    public void ExpandHosts_30ビットは2件を返す()
        => Assert.Equal(2, NetworkUtil.ExpandHosts("192.168.1.0/30").Count);

    [Fact]
    public void ExpandHosts_上限を超えると例外にする()
    {
        var ex = Assert.Throws<ArgumentException>(() => NetworkUtil.ExpandHosts("10.0.0.0/8"));
        Assert.Contains("上限", ex.Message);
    }

    [Fact]
    public void ExpandHosts_書式が不正なら例外にする()
        => Assert.Throws<ArgumentException>(() => NetworkUtil.ExpandHosts("192.168.1.0"));

    [Theory]
    [InlineData("127.0.0.1", "local")]
    [InlineData("10.20.30.40", "private")]
    [InlineData("172.16.0.1", "private")]
    [InlineData("172.32.0.1", "public")]
    [InlineData("192.168.0.1", "private")]
    [InlineData("169.254.1.1", "linklocal")]
    [InlineData("100.64.0.1", "cgnat")]
    [InlineData("8.8.8.8", "public")]
    [InlineData("", "unknown")]
    public void ClassifyZone_社内と外部を判定する(string ip, string expected)
        => Assert.Equal(expected, NetworkUtil.ClassifyZone(ip));

    [Fact]
    public void ParseArpTable_日本語環境のarp出力から取り出せる()
    {
        const string output = """
            インターフェイス: 192.168.1.5 --- 0xc
              インターネット アドレス      物理アドレス           種類
              192.168.1.1           aa-bb-cc-dd-ee-ff     動的
              192.168.1.20          11-22-33-44-55-66     動的
              192.168.1.255         ff-ff-ff-ff-ff-ff     静的
              224.0.0.22            01-00-5e-00-00-16     静的
            """;

        var map = NetworkUtil.ParseArpTable(output);

        Assert.Equal(2, map.Count);
        Assert.Equal("AA-BB-CC-DD-EE-FF", map["192.168.1.1"]);
        Assert.Equal("11-22-33-44-55-66", map["192.168.1.20"]);
        Assert.False(map.ContainsKey("192.168.1.255"));
        Assert.False(map.ContainsKey("224.0.0.22"));
    }

    [Fact]
    public void ParseArpTable_英語環境のarp出力も読める()
    {
        const string output = """
            Interface: 10.0.0.5 --- 0x5
              Internet Address      Physical Address      Type
              10.0.0.1              00-15-5d-01-02-03     dynamic
            """;

        var map = NetworkUtil.ParseArpTable(output);
        Assert.Equal("00-15-5D-01-02-03", map["10.0.0.1"]);
    }

    [Fact]
    public void ParseArpTable_空文字でも例外にならない()
        => Assert.Empty(NetworkUtil.ParseArpTable(string.Empty));

    [Theory]
    [InlineData("00-15-5D-01-02-03", "00-15-5D")]
    [InlineData("00:15:5d:01:02:03", "00-15-5D")]
    [InlineData("00155D010203", "00-15-5D")]
    [InlineData(null, null)]
    public void GetOui_先頭3バイトを取り出す(string? mac, string? expected)
        => Assert.Equal(expected, NetworkUtil.GetOui(mac));

    [Theory]
    [InlineData("00:15:5d:01:02:03", "00-15-5D-01-02-03")]
    [InlineData("00155D010203", "00-15-5D-01-02-03")]
    [InlineData("  00-15-5D-01-02-03 ", "00-15-5D-01-02-03")]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    public void NormalizeMac_表記を揃える(string? input, string? expected)
        => Assert.Equal(expected, NetworkRepository.NormalizeMac(input));

    [Fact]
    public void ZoneDisplayName_すべての区分に表示名がある()
    {
        foreach (var zone in new[] { "local", "private", "linklocal", "cgnat", "public", "unknown" })
        {
            Assert.False(string.IsNullOrWhiteSpace(NetworkUtil.ZoneDisplayName(zone)));
        }
    }

    [Fact]
    public void GetLocalSubnets_実機のNICから情報を取得できる()
    {
        var subnets = NetworkUtil.GetLocalSubnets();

        // ネットワークが無い環境も考慮し、取得できた場合の内容だけ検証する
        foreach (var subnet in subnets)
        {
            Assert.True(NetworkUtil.TryParseCidr(subnet.Cidr, out _, out var prefix));
            Assert.InRange(prefix, 8, 32);
            Assert.False(string.IsNullOrWhiteSpace(subnet.InterfaceName));
        }
    }
}
