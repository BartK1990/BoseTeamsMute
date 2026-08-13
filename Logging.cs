using System.Text;

namespace BoseTeamsMute
{
    /// <summary>
    /// Minimal diagnostic log so "the MFB press does nothing" can actually be
    /// debugged: it records which raw VK codes the hook sees and whether the
    /// Win+Alt+K injection succeeded, without logging ordinary keystrokes
    /// (only the small whitelist of media/volume VKs ever gets written).
    /// </summary>
    public static class Log
    {
        private static readonly string LogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BoseTeamsMute", "debug.log");

        private static readonly object Gate = new();

        public static string FilePath => LogPath;

        public static void Write(string message)
        {
            lock (Gate)
            {
                try
                {
                    var dir = Path.GetDirectoryName(LogPath)!;
                    Directory.CreateDirectory(dir);

                    // Cheap rotation: don't let this grow without bound.
                    if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 512 * 1024)
                        File.Delete(LogPath);

                    File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}", Encoding.UTF8);
                }
                catch
                {
                    // Diagnostics must never take the app down.
                }
            }
        }
    }
}
