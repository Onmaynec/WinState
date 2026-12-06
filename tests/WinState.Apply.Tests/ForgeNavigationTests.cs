using Spectre.Console;
using Spectre.Console.Testing;
using WinState.Terminal;
using WinState.App;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class ForgeNavigationTests
{
    [Theory]
    [InlineData(0, "overview")]
    [InlineData(1, "profiles")]
    [InlineData(2, "workspace")]
    [InlineData(3, "drift")]
    [InlineData(4, "transactions")]
    [InlineData(5, "doctor")]
    [InlineData(6, "legacy")]
    [InlineData(7, "portable")]
    [InlineData(8, "exit")]
    public void Forge2MenuRoutesByStableKey(int down, string expected)
    {
        var console = new TestConsole().Interactive();
        for (var i = 0; i < down; i++)
            console.Input.PushKey(ConsoleKey.DownArrow);
        console.Input.PushKey(ConsoleKey.Enter);
        Assert.Equal(expected, console.Prompt(ForgeShell.CreateMenu("Раздел", ForgeShell.MainMenu)).Id);
    }

    [Fact]
    public void Forge2ConfirmationDefaultsToNo()
    {
        var console = new TestConsole().Interactive();
        console.Input.PushKey(ConsoleKey.Enter);
        Assert.Equal("no", console.Prompt(ForgeShell.CreateConfirmationPrompt("Применить?")).Id);
    }

    [Fact]
    public void Forge2SearchAndMarkupAreSafe()
    {
        Assert.True(ForgeShell.Matches("РАБОТА [dev]", "Работа", "profiles/[dev].yaml"));
        Assert.False(ForgeShell.Matches("РАБОТА other", "Работа", "profiles/[dev].yaml"));
        Assert.Equal("[[red]] X ", ForgeShell.Safe("[red]\u001bX\u202e"));
    }

    [Fact]
    public async Task Forge2DemoDoesNotInitializeHome()
    {
        var root = Path.Combine(Path.GetTempPath(), $"winstate-forge-demo-{Guid.NewGuid():N}");
        try
        {
            await using var application = WinStateApplication.Create(root, quiet: true);
            var console = new TestConsole();
            var shell = new ForgeShell(application, console);
            Assert.Equal(0, await shell.RunAsync(true, CancellationToken.None));
            Assert.Contains("FORGE CONTROL FABRIC", console.Output);
            Assert.Contains("windows.system", console.Output);
            Assert.Contains("transactions", console.Output);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData(0, "[01]")]
    [InlineData(1, "[02]")]
    [InlineData(2, "[00]")]
    public void ChannelMenuSupportsKeyboardSelection(int down, string expected)
    {
        var console = new TestConsole().Interactive();
        for (var i = 0; i < down; i++)
            console.Input.PushKey(ConsoleKey.DownArrow);
        console.Input.PushKey(ConsoleKey.Enter);
        var selected = console.Prompt(CyberForgeShell.CreateChannelPrompt());
        Assert.StartsWith(expected, selected);
    }

    [Fact]
    public void OperationMenuCanReturnToMainMenu()
    {
        var console = new TestConsole().Interactive();
        for (var i = 0; i < 3; i++)
            console.Input.PushKey(ConsoleKey.DownArrow);
        console.Input.PushKey(ConsoleKey.Enter);
        Assert.StartsWith("[00]", console.Prompt(CyberForgeShell.CreateOperationPrompt()));
    }

    [Fact]
    public void SingleProfileWithMarkupCharactersCanBeSelected()
    {
        var console = new TestConsole().Interactive();
        console.Input.PushKey(ConsoleKey.Enter);
        const string path = "profiles/[work] [test].yaml";
        Assert.Equal(path, console.Prompt(CyberForgeShell.CreateProfilePrompt([path])));
    }
}
