namespace DnsFix.Core;

/// <summary>The single exe's mode decision, kept in Core (not in the
/// WinForms project) so it is unit-testable on any platform: the GUI
/// project targets Microsoft.WindowsDesktop.App, which cannot even
/// load on this Linux VM, so a dispatch function living there could
/// only ever be checked by reading its source. This one is executed
/// by the tests below (V041).</summary>
public static class CliDispatch
{
    public enum Mode
    {
        /// <summary>No arguments: double-click opens the GUI window.</summary>
        Gui,
        /// <summary>--service: run under the Service Control Manager.</summary>
        Service,
        /// <summary>Anything else: the CLI (detect/fix/unfix/...).</summary>
        Cli,
    }

    /// <summary>No arguments = GUI, --service anywhere = service host,
    /// anything else = CLI. The GUI path must never attach a console;
    /// the service path must never open a window.</summary>
    public static Mode ModeFor(string[] args) =>
        args.Length == 0 ? Mode.Gui
        : args.Contains("--service") ? Mode.Service
        : Mode.Cli;
}
