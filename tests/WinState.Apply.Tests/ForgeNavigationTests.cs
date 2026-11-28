using Spectre.Console;
using Spectre.Console.Testing;
using WinState.Terminal;
using Xunit;

namespace WinState.Apply.Tests;

public sealed class ForgeNavigationTests
{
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
