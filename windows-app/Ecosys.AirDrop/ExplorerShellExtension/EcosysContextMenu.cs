using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Ecosys.AirDrop.Shell;

/// <summary>
/// Windows 11 Explorer Context Menu integration ("AirDrop to iPhone") + Named Pipe dispatcher.
/// </summary>
[ComVisible(true)]
[Guid("D7E8F9A0-1234-4B5C-8D6E-9F0A1B2C3D4E")]
public sealed class EcosysContextMenu
{
    public const string PipeName = "Ecosys_Explorer_IPC_v1";
    public const string MenuTitle = "AirDrop to iPhone";

    /// <summary>
    /// Registers per-user Windows Explorer context menu under HKCU\Software\Classes\*\shell\EcosysAirDrop
    /// so no admin rights are required.
    /// </summary>
    public static void RegisterContextMenu(string exePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\*\shell\EcosysAirDrop");
        key.SetValue(null, MenuTitle);
        key.SetValue("Icon", $"\"{exePath}\",0");

        using var cmd = key.CreateSubKey("command");
        cmd.SetValue(null, $"\"{exePath}\" --airdrop \"%1\"");
    }

    public static void UnregisterContextMenu()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\*\shell\EcosysAirDrop", throwOnMissingSubKey: false);
    }

    /// <summary>
    /// Sends selected file paths to the running Ecosys tray daemon over named pipe.
    /// </summary>
    public static async Task<bool> DispatchToRunningDaemonAsync(
        IEnumerable<string> filePaths,
        CancellationToken ct = default,
        string pipeName = PipeName)
    {
        try
        {
            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
            await client.ConnectAsync(1500, ct);
            var payload = string.Join('\n', filePaths);
            var bytes = Encoding.UTF8.GetBytes(payload);
            await client.WriteAsync(bytes, ct);
            await client.FlushAsync(ct);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
