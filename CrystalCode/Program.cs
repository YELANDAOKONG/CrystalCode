using Spectre.Console.Cli;

using CrystalCode.Authentication;
using CrystalCode.Commands;
using CrystalCode.Connections;
using CrystalCode.Display.Shell;
using CrystalCode.Searching;

namespace CrystalCode;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var outputEncoding = ConsoleTextEncoding.UseUtf8Output();
        ConnectionsHost.Register();
        if (args.Length > 0 && args[0] == "__complete")
        {
            return await ShellCompletion.RunAsync(args);
        }

        AuthenticationHost.Register();
        SearchingHost.Register();
        if (VersionCommand.IsVersionRequest(args))
        {
            VersionCommand.Write(Console.Out);
            return 0;
        }

        var app = new CommandApp<RunCommand>();
        app.Configure(static config =>
        {
            config.SetApplicationName("crystal");
            config.UseStrictParsing();
            config.AddCommand<TaskRunCommand>("run")
                .WithDescription("Run one task without a terminal and exit.");
            config.AddCommand<SpaceCommand>("space")
                .WithDescription("Open the operator space and start the terminal.");
            config.AddCommand<ServerCommand>("server")
                .WithDescription("Serve one session over HTTP for other front ends.");
            config.AddCommand<WebCommand>("web")
                .WithDescription("Serve one session over HTTP together with the web front end in the Crystal home.");
            config.AddCommand<BridgeCommand>("bridge")
                .WithDescription("Serve one session to an ACP editor over stdin and stdout.");
            config.AddBranch<SessionConvertSettings>("sessions", sessions =>
            {
                sessions.SetDescription("Convert saved sessions between JSON and SQLite.");
                sessions.AddCommand<SessionConvertCommand>("convert")
                    .WithDescription("Copy sessions between JSON and SQLite without deleting the source.");
            });
            config.AddBranch<ExtensionSettings>("plugins", plugins =>
            {
                plugins.SetDescription("List, show, enable, or disable one plugin directory.");
                plugins.AddCommand<PluginsListCommand>("list")
                    .WithDescription("List plugin directories, including disabled ones.");
                plugins.AddCommand<PluginsShowCommand>("show")
                    .WithDescription("Show one plugin manifest.");
                plugins.AddCommand<PluginsEnableCommand>("enable")
                    .WithDescription("Enable one plugin directory.");
                plugins.AddCommand<PluginsDisableCommand>("disable")
                    .WithDescription("Disable one plugin directory.");
            });
            config.AddBranch<ExtensionSettings>("tools", tools =>
            {
                tools.SetDescription("List, show, enable, or disable one external tool set.");
                tools.AddCommand<ToolsListCommand>("list")
                    .WithDescription("List external tool set directories, including disabled ones.");
                tools.AddCommand<ToolsShowCommand>("show")
                    .WithDescription("Show one external tool set manifest.");
                tools.AddCommand<ToolsEnableCommand>("enable")
                    .WithDescription("Enable one external tool set directory.");
                tools.AddCommand<ToolsDisableCommand>("disable")
                    .WithDescription("Disable one external tool set directory.");
            });
            config.AddBranch<ExtensionSettings>("mcp", mcp =>
            {
                mcp.SetDescription("List, show, enable, or disable one MCP server.");
                mcp.AddCommand<McpListCommand>("list")
                    .WithDescription("List MCP servers, including disabled ones.");
                mcp.AddCommand<McpShowCommand>("show")
                    .WithDescription("Show one MCP server without its command, arguments, or headers.");
                mcp.AddCommand<McpEnableCommand>("enable")
                    .WithDescription("Enable one MCP server.");
                mcp.AddCommand<McpDisableCommand>("disable")
                    .WithDescription("Disable one MCP server.");
            });
            config.AddBranch<SkillsSettings>("skills", skills =>
            {
                skills.SetDescription("List or show the skills found for the workspace.");
                skills.AddCommand<SkillsListCommand>("list")
                    .WithDescription("List the skills found for the workspace.");
                skills.AddCommand<SkillsShowCommand>("show")
                    .WithDescription("Show one skill.");
            });
            config.AddBranch<PromptSetCommandSettings>("promptsets", promptSets =>
            {
                promptSets.SetDescription("List, show, enable, or disable one Home prompt set.");
                promptSets.AddCommand<PromptSetsListCommand>("list")
                    .WithDescription("List Home prompt sets, including disabled ones.");
                promptSets.AddCommand<PromptSetsShowCommand>("show")
                    .WithDescription("Show one prompt set manifest.");
                promptSets.AddCommand<PromptSetsEnableCommand>("enable")
                    .WithDescription("Enable one prompt set and disable the others.");
                promptSets.AddCommand<PromptSetsDisableCommand>("disable")
                    .WithDescription("Disable one prompt set.");
            });
            config.AddBranch<PromptAttachmentCommandSettings>("prompt-attachments", attachments =>
            {
                attachments.SetDescription("List, show, enable, or disable one prompt attachment.");
                attachments.AddCommand<PromptAttachmentsListCommand>("list")
                    .WithDescription("List prompt attachments, including disabled ones.");
                attachments.AddCommand<PromptAttachmentsShowCommand>("show")
                    .WithDescription("Show one prompt attachment manifest.");
                attachments.AddCommand<PromptAttachmentsEnableCommand>("enable")
                    .WithDescription("Enable one prompt attachment.");
                attachments.AddCommand<PromptAttachmentsDisableCommand>("disable")
                    .WithDescription("Disable one prompt attachment.");
            });
            config.AddCommand<LoginCommand>("login")
                .WithDescription("Sign in to an account provider.");
            config.AddCommand<LogoutCommand>("logout")
                .WithDescription("Remove the saved login of an account provider.");
            config.AddCommand<VersionCommand>("version")
                .WithDescription("Print the build identity and exit. --version prints the same text.");
        });

        return await app.RunAsync(args);
    }
}
