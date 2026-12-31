using AutoFixture;
using NSubstitute;

namespace Snapus.Tests;

public sealed class SettingsTests
{
    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void Parse_ReadsEveryKey()
    {
        var s = Settings.Parse(
            "[Snapus]\nHotkey=Ctrl+F9\nLastFolder=C:\\Shots\nColor=#112233\nCustomColor=#445566\nAccentColor=#1B5E20\n"
            + "CustomColors=#000001,#000002\nSize=3\nBorder=1\nBorderColor=#ABCDEF\nBorderWidth=5\n");

        s.Hotkey.Should().Be("Ctrl+F9");
        s.LastFolder.Should().Be("C:\\Shots");
        s.Color.Should().Be(0x112233u);
        s.CustomColor.Should().Be(0x445566u);
        s.AccentColor.Should().Be(0x1B5E20u);
        s.CustomColors.Take(3).Should().Equal(1u, 2u, 0xFFFFFFu);
        s.Size.Should().Be(2);
        s.BorderOn.Should().BeTrue();
        s.BorderWidth.Should().Be(5u);
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void Parse_KeepsDefaultsOnBadValues()
    {
        var s = Settings.Parse("Hotkey=Ctrl+Nope\nColor=red\nAccentColor=#12345\nSize=9\nBorderWidth=0\nBorder=maybe\n");

        s.Should().Be(new Settings());
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void ToIni_RoundTrips()
    {
        var fixture = new Fixture();
        var s = new Settings
        {
            Hotkey = "Win+Shift+A",
            LastFolder = "D:\\" + fixture.Create<string>(),
            Size = 0,
            BorderOn = true,
            AccentColor = 0x2E7D32,
        };
        s.CustomColors[15] = 0x654321;

        Settings.Parse(s.ToIni()).Should().Be(s);
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void MergeInto_KeepsCommentsAndUnknownLinesAndUpdatesValues()
    {
        var s = new Settings { AccentColor = 0x1B5E20, Size = 2 };

        var text = s.MergeInto("[Snapus]\r\nAccentColor=#2E7D32\n;AccentColor=#2E7D32\nFoo=bar\nSize=1\n");

        var lines = text.Split("\r\n");
        lines.Take(5).Should().Equal("[Snapus]", "AccentColor=#1B5E20", ";AccentColor=#2E7D32", "Foo=bar", "Size=3");
        lines.Should().Contain("Hotkey=PrintScreen").And.ContainSingle(l => l.StartsWith("AccentColor="));
        Settings.Parse(text).Should().Be(s);
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Category", "DataIntegrity")]
    [Trait("Area", "Settings")]
    public void MergeInto_WithLoaded_RewritesOnlyChangedKeys()
    {
        // The file could not be read, so the loaded settings are defaults; then the user picks a colour.
        var loaded = new Settings();
        var s = new Settings { Color = 0x43A047 };

        var text = s.MergeInto("[Snapus]\r\nHotkey=Ctrl+F12\r\nColor=#000000\r\nAccentColor=#2E7D32\r\n", loaded);

        text.Split("\r\n").Take(4).Should().Equal("[Snapus]", "Hotkey=Ctrl+F12", "Color=#43A047", "AccentColor=#2E7D32");
        text.Should().Contain("Size=2", "keys the file lacks are still appended");
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void MergeInto_EmptyFileGivesFullIni()
    {
        var s = new Settings { Hotkey = "Ctrl+F9" };

        s.MergeInto("").Should().Be(s.ToIni());
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void ChoosePath_PrefersExistingFileNextToExe()
    {
        var exists = Substitute.For<Func<string, bool>>();
        var canCreate = Substitute.For<Func<string, bool>>();
        exists(Arg.Any<string>()).Returns(true);

        Settings.ChoosePath("C:\\app", "C:\\ad", exists, canCreate).Should().Be(Path.Combine("C:\\app", Settings.FILE_NAME));
        canCreate.DidNotReceive()(Arg.Any<string>());
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void ChoosePath_CreatesNextToExeWhenWritable()
    {
        Settings.ChoosePath("C:\\app", "C:\\ad", _ => false, _ => true).Should().Be(Path.Combine("C:\\app", Settings.FILE_NAME));
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void ChoosePath_FallsBackToAppData()
    {
        Settings.ChoosePath("C:\\app", "C:\\ad", _ => false, _ => false).Should().Be(Path.Combine("C:\\ad", "Snapus", Settings.FILE_NAME));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [Trait("Area", "Hotkey")]
    [InlineData("PrintScreen", 0u, 0x2Cu)]
    [InlineData("ctrl + shift + s", Settings.MOD_CONTROL | Settings.MOD_SHIFT, (uint)'S')]
    [InlineData("Alt+F12", Settings.MOD_ALT, 0x7Bu)]
    [InlineData("Win+1", Settings.MOD_WIN, (uint)'1')]
    public void ParseHotkey_AcceptsValidKeys(string text, uint mods, uint vk)
    {
        Settings.ParseHotkey(text).Should().Be((mods, vk));
    }

    [Theory]
    [Trait("Category", "Unit")]
    [Trait("Area", "Hotkey")]
    [InlineData("Ctrl+Shift")]
    [InlineData("A+B")]
    [InlineData("F25")]
    public void ParseHotkey_RejectsInvalidKeys(string text)
    {
        Settings.ParseHotkey(text).Should().BeNull();
    }

    [Theory]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    [InlineData("", null)]
    [InlineData(";AppendFill=#000000", null)]
    [InlineData("AppendFill=auto", null)]
    [InlineData("AppendFill=#1E1E1E", 0x1E1E1Eu)]
    public void Parse_AppendFill_IsAutoUnlessAColourIsSet(string ini, uint? expected)
    {
        Settings.Parse(ini).AppendFill.Should().Be(expected);
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void ToIni_AppendFill_RoundTrips()
    {
        var s = new Settings { AppendFill = 0x000000 };

        s.ToIni().Should().Contain("AppendFill=#000000");
        Settings.Parse(s.ToIni()).Should().Be(s);
        new Settings().ToIni().Should().Contain("AppendFill=auto");
    }

    [Fact]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    public void ToIni_ExamplesAreCommentedOut()
    {
        var ini = new Settings().ToIni();

        ini.Split("\r\n").Should().Contain(";AppendFill=#FFFFFF").And.Contain(";Hotkey=Ctrl+Shift+S");
        Settings.Parse(ini).Should().Be(new Settings());
    }

    [Theory]
    [Trait("Category", "Unit")]
    [Trait("Area", "Settings")]
    [InlineData("Toolbar=icons", true)]
    [InlineData("Toolbar=Icons", true)]
    [InlineData("Toolbar=text", false)]
    [InlineData("Toolbar=nope", false)]
    [InlineData("", false)]
    public void Parse_Toolbar_IsTextUnlessIconsAreSet(string ini, bool icons)
    {
        var s = Settings.Parse(ini);

        s.ToolbarIcons.Should().Be(icons);
        Settings.Parse(s.ToIni()).ToolbarIcons.Should().Be(icons);
    }
}
