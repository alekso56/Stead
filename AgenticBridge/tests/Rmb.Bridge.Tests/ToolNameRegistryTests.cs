using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Rmb.Bridge.Naming;

namespace Rmb.Bridge.Tests;

/// <summary>R11: exposed tool names (09-m1-interface-contracts.md §3). Contract M1-C1.</summary>
public sealed class ToolNameRegistryTests : IDisposable
{
    private static readonly Regex ClientNamePattern = new("^[a-zA-Z0-9_-]{1,64}$");

    private readonly string _directory = Directory.CreateTempSubdirectory("rmb-naming-").FullName;

    private string AliasFile => Path.Combine(_directory, "aliases.json");

    private ToolNameRegistry NewRegistry() => new(new JsonFileAliasStore(AliasFile));

    [Fact]
    public void T_R11_01_exposed_names_match_the_strictest_client_pattern()
    {
        var registry = NewRegistry();
        RemoteToolAddress[] addresses =
        [
            new("annapc", "files", "read_file"),
            new("annapc", "files", "list_folder"),
            new("officepc", "unity-mcp", "manage_scene"),
            new("Anna's PC", "GitHub (VS Code)", "create.issue"),
        ];

        foreach (var address in addresses)
        {
            var name = registry.GetExposedName(address);
            Assert.Matches(ClientNamePattern, name);
            Assert.True(registry.TryResolve(name, out var resolved));
            Assert.Equal(address, resolved);
        }

        Assert.Equal("annapc_files_read_file", registry.GetExposedName(new("annapc", "files", "read_file")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(200)]
    public void T_R11_02_tool_names_of_any_length_become_valid_unique_names(int toolNameLength)
    {
        var registry = NewRegistry();
        var address = new RemoteToolAddress("annapc", "files", new string('a', toolNameLength));

        var name = registry.GetExposedName(address);

        Assert.Matches(ClientNamePattern, name);
        Assert.True(registry.TryResolve(name, out var resolved));
        Assert.Equal(address, resolved);

        var fullName = "annapc_files_" + address.ToolName;
        if (fullName.Length <= 64)
        {
            Assert.Equal(fullName, name);
        }
        else
        {
            Assert.Equal(fullName[..57] + "_" + HashSuffix(fullName), name);
        }
    }

    [Theory]
    [InlineData("read file")]
    [InlineData("v1.read")]
    [InlineData("læs_fil")]
    [InlineData("工具")]
    public void T_R11_02_characters_outside_the_pattern_are_replaced(string toolName)
    {
        var registry = NewRegistry();
        var address = new RemoteToolAddress("annapc", "files", toolName);

        var name = registry.GetExposedName(address);

        Assert.Matches(ClientNamePattern, name);
        Assert.StartsWith("annapc_files_", name);
        Assert.True(registry.TryResolve(name, out var resolved));
        Assert.Equal(address, resolved);
    }

    [Fact]
    public void T_R11_02_target_alias_and_server_name_are_shortened()
    {
        var registry = NewRegistry();

        var name = registry.GetExposedName(new("verylongtargetalias", "averyverylongservername", "t"));

        Assert.Equal("verylong_averyverylon_t", name);
    }

    [Fact]
    public void T_R11_03_names_that_collide_after_sanitizing_get_distinct_names()
    {
        var registry = NewRegistry();
        var first = new RemoteToolAddress("annapc", "files", "read_file");
        var second = new RemoteToolAddress("annapc", "files", "read.file");

        var firstName = registry.GetExposedName(first);
        var secondName = registry.GetExposedName(second);

        Assert.Equal("annapc_files_read_file", firstName);
        Assert.Equal("annapc_files_read_file_" + HashSuffix("annapc_files_read.file"), secondName);
        AssertResolvesTo(registry, firstName, first);
        AssertResolvesTo(registry, secondName, second);
    }

    [Fact]
    public void T_R11_03_long_names_that_share_a_prefix_get_distinct_names()
    {
        var registry = NewRegistry();
        var prefix = new string('b', 150);
        var first = new RemoteToolAddress("annapc", "files", prefix + "_one");
        var second = new RemoteToolAddress("annapc", "files", prefix + "_two");

        var firstName = registry.GetExposedName(first);
        var secondName = registry.GetExposedName(second);

        Assert.NotEqual(firstName, secondName);
        Assert.Matches(ClientNamePattern, firstName);
        Assert.Matches(ClientNamePattern, secondName);
        AssertResolvesTo(registry, firstName, first);
        AssertResolvesTo(registry, secondName, second);
    }

    [Fact]
    public void T_R11_03_a_collision_of_the_hash_suffix_gets_a_longer_suffix()
    {
        // Contract M1-C3 (DEV-002): these two full names share the first 6 hex characters of SHA-256
        // (18f0c2…), so their 6-character names collide. The 8-character candidate for the second name
        // has a shorter base and is a different, free string, so it is used.
        var registry = NewRegistry();
        var prefix = new string('a', 65);
        var first = new RemoteToolAddress("target", "server", prefix + "2070");
        var second = new RemoteToolAddress("target", "server", prefix + "2546");
        var firstFull = "target_server_" + first.ToolName;
        var secondFull = "target_server_" + second.ToolName;

        var firstName = registry.GetExposedName(first);
        var secondName = registry.GetExposedName(second);

        Assert.Equal(firstFull[..57] + "_" + HashSuffix(firstFull), firstName);
        Assert.Equal(secondFull[..55] + "_" + Hash(secondFull)[..8], secondName);
        Assert.Matches(ClientNamePattern, secondName);
        AssertResolvesTo(registry, firstName, first);
        AssertResolvesTo(registry, secondName, second);
    }

    [Fact]
    public void T_R11_04_names_survive_a_restart()
    {
        RemoteToolAddress[] addresses =
        [
            new("annapc", "files", "read_file"),
            new("annapc", "files", "read.file"),
            new("annapc", "files", new string('c', 120)),
        ];
        var original = NewRegistry();
        var names = addresses.Select(original.GetExposedName).ToArray();

        var reloaded = NewRegistry();

        for (var index = addresses.Length - 1; index >= 0; index--)
        {
            AssertResolvesTo(reloaded, names[index], addresses[index]);
            Assert.Equal(names[index], reloaded.GetExposedName(addresses[index]));
        }
    }

    [Fact]
    public void Unknown_names_do_not_resolve()
    {
        var registry = NewRegistry();

        Assert.False(registry.TryResolve("annapc_files_never_seen", out _));
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static void AssertResolvesTo(ToolNameRegistry registry, string name, RemoteToolAddress expected)
    {
        Assert.True(registry.TryResolve(name, out var resolved), $"{name} did not resolve");
        Assert.Equal(expected, resolved);
    }

    private static string HashSuffix(string unsanitizedFullName) => Hash(unsanitizedFullName)[..6];

    private static string Hash(string unsanitizedFullName) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(unsanitizedFullName)));
}
