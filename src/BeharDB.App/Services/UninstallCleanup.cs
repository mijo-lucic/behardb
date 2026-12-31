using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using BeharDB.Storage;
using Velopack;

namespace BeharDB.App.Services;

/// <summary>
/// When BeharDB is uninstalled on Windows, asks whether to delete the saved connections, their passwords and
/// the settings as well, or to keep them for a later installation. macOS and Linux have no uninstaller that
/// runs BeharDB, so there the README says where the data stays.
/// </summary>
public static class UninstallCleanup
{
    public const string Title = "Uninstall BeharDB";

    /// <summary>
    /// Velopack ends BeharDB 30 seconds into its uninstall hook. A question left unanswered this long
    /// keeps the data, which is the choice that loses nothing.
    /// </summary>
    public static readonly TimeSpan AnswerTime = TimeSpan.FromSeconds(25);

    public static string Question(string folder) =>
        $"BeharDB keeps your saved connections, their passwords and your settings in:\n{folder}\n\n" +
        "Delete them as well?\n\n" +
        "Yes deletes them for good. No keeps them, so BeharDB finds your connections again if you install it later.";

    public static string DeleteFailed(string folder, string reason) =>
        $"BeharDB could not delete all of its data: {reason}\n\nDelete this folder yourself:\n{folder}";

    /// <summary>
    /// Asks, if the folder holds anything, and deletes the folder when the answer is yes.
    /// Returns true when it deleted the folder.
    /// </summary>
    /// <param name="askDelete">Shows the question; true means delete.</param>
    /// <param name="tell">Shows a message, here that the folder could not be deleted.</param>
    public static bool Run(string folder, Func<string, bool> askDelete, Action<string> tell)
    {
        if (!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            return false;
        }
        if (!askDelete(Question(folder)))
        {
            return false;
        }
        try
        {
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            tell(DeleteFailed(folder, ex.Message));
            return false;
        }
    }

    /// <summary>The uninstall hook: asks about BeharDB's own folder with Windows message boxes.</summary>
    [SupportedOSPlatform("windows")]
    public static void AskAboutSavedData(SemanticVersion version) =>
        Run(AppPaths.DataDirectory, AskWithMessageBox, TellWithMessageBox);

    /// <summary>Asks with a Windows message box whose default is No. No answer within <see cref="AnswerTime"/> counts as No.</summary>
    [SupportedOSPlatform("windows")]
    public static bool AskWithMessageBox(string question) =>
        ShowMessageBox(question, MB_YESNO | MB_ICONQUESTION | MB_DEFBUTTON2) == IDYES;

    [SupportedOSPlatform("windows")]
    public static void TellWithMessageBox(string message) => ShowMessageBox(message, MB_OK | MB_ICONWARNING);

    /// <summary>
    /// Shows the box on a thread of its own and waits for it at most <see cref="AnswerTime"/>. When the time is up,
    /// the hook returns, Velopack ends the process, and the box goes with it.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static int ShowMessageBox(string text, uint type)
    {
        int result = 0;
        var thread = new Thread(() => result = MessageBoxW(IntPtr.Zero, text, Title, type | MB_SETFOREGROUND | MB_TOPMOST))
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(AnswerTime) ? result : 0;
    }

    private const uint MB_OK = 0x0;
    private const uint MB_YESNO = 0x4;
    private const uint MB_ICONWARNING = 0x30;
    private const uint MB_ICONQUESTION = 0x20;
    private const uint MB_DEFBUTTON2 = 0x100;
    private const uint MB_SETFOREGROUND = 0x10000;
    private const uint MB_TOPMOST = 0x40000;
    private const int IDYES = 6;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [SupportedOSPlatform("windows")]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
