using System;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace MusicBeePlugin
{
    /// <summary>
    /// Minimal host contract used to prove discovery and lifecycle behavior.
    /// </summary>
    public partial class Plugin
    {
        private const long MaximumLifecycleLogBytes = 1024 * 1024;
        private readonly PluginInfo about = new PluginInfo();
        private MusicBeeApiInterface mbApiInterface;
        private string? logPath;
        private string? pluginStoragePath;
        private ShmembeeForm? shmembeeForm;

        public PluginInfo Initialise(IntPtr apiInterfacePtr)
        {
            mbApiInterface = new MusicBeeApiInterface();
            mbApiInterface.Initialise(apiInterfacePtr);

            about.PluginInfoVersion = PluginInfoVersion;
            about.Type = PluginType.General;
            about.Name = "Shmembee";
            about.Description = "Safe MusicBee and shmemplay playlist synchronization.";
            about.Author = "shmemcat";
            about.TargetApplication = string.Empty;
            about.VersionMajor = 0;
            about.VersionMinor = 1;
            about.Revision = 0;
            about.MinInterfaceVersion = MinInterfaceVersion;
            about.MinApiRevision = MinApiRevision;
            about.ReceiveNotifications = ReceiveNotificationFlags.StartupOnly;
            about.ConfigurationPanelHeight = 0;

            string? hostStoragePath = mbApiInterface.Setting_GetPersistentStoragePath == null
                ? null
                : mbApiInterface.Setting_GetPersistentStoragePath();
            string storagePath = string.IsNullOrWhiteSpace(hostStoragePath)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "MusicBee")
                : hostStoragePath!.Trim();
            pluginStoragePath = Path.Combine(storagePath, "Shmembee");
            Directory.CreateDirectory(pluginStoragePath);
            logPath = Path.Combine(pluginStoragePath, "lifecycle.log");
            WriteLifecycleEvent("Initialise", "API revision " + mbApiInterface.ApiRevision);
            if (mbApiInterface.MB_AddMenuItem != null)
            {
                mbApiInterface.MB_AddMenuItem(
                    "mnuTools/Shmembee: Open playlist sync",
                    string.Empty,
                    OpenShmembee);
            }

            return about;
        }

        public bool Configure(IntPtr panelHandle)
        {
            WriteLifecycleEvent("Configure", "Preferences opened");
            return false;
        }

        public void SaveSettings()
        {
            WriteLifecycleEvent("SaveSettings", "No settings available");
        }

        public void Close(PluginCloseReason reason)
        {
            ShmembeeForm? form = shmembeeForm;
            shmembeeForm = null;
            if (form != null && !form.IsDisposed)
            {
                form.CloseForHostShutdown();
            }

            WriteLifecycleEvent("Close", reason.ToString());
        }

        public void Uninstall()
        {
            WriteLifecycleEvent("Uninstall", "Plugin disabled or removed");
        }

        public void ReceiveNotification(string sourceFileUrl, NotificationType type)
        {
            WriteLifecycleEvent("Notification", type.ToString());
        }

        private void OpenShmembee(object sender, EventArgs eventArgs)
        {
            if (string.IsNullOrEmpty(pluginStoragePath))
            {
                ShowError("MusicBee did not provide a persistent storage path.");
                return;
            }

            try
            {
                if (shmembeeForm != null && !shmembeeForm.IsDisposed)
                {
                    if (shmembeeForm.WindowState == FormWindowState.Minimized)
                    {
                        shmembeeForm.WindowState = FormWindowState.Normal;
                    }

                    shmembeeForm.Show();
                    shmembeeForm.Activate();
                    shmembeeForm.BringToFront();
                    return;
                }

                string storagePath = pluginStoragePath
                    ?? throw new InvalidOperationException(
                        "MusicBee did not provide a persistent storage path.");
                ShmembeeForm? createdForm = null;
                try
                {
                    createdForm = new ShmembeeForm(
                        new PlaylistSyncController(
                            mbApiInterface,
                            storagePath),
                        MusicBeeTheme.FromApi(mbApiInterface),
                        storagePath);
                    createdForm.FormClosed += (_, _) =>
                    {
                        ShmembeeForm? closed = shmembeeForm;
                        shmembeeForm = null;
                        closed?.Dispose();
                    };
                    IntPtr ownerHandle = mbApiInterface.MB_GetWindowHandle == null
                        ? IntPtr.Zero
                        : mbApiInterface.MB_GetWindowHandle();
                    if (ownerHandle == IntPtr.Zero)
                    {
                        createdForm.Show();
                    }
                    else
                    {
                        createdForm.Show(new NativeWindowOwner(ownerHandle));
                    }

                    shmembeeForm = createdForm;
                    createdForm = null;
                }
                finally
                {
                    createdForm?.Dispose();
                }
            }
            catch (Exception exception)
            {
                ShowError(exception.Message);
            }
        }

        private sealed class NativeWindowOwner : IWin32Window
        {
            public NativeWindowOwner(IntPtr handle)
            {
                Handle = handle;
            }

            public IntPtr Handle { get; }
        }

        private static void ShowError(string message)
        {
            MessageBox.Show(
                message,
                "Shmembee",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        private void WriteLifecycleEvent(string eventName, string detail)
        {
            if (string.IsNullOrEmpty(logPath))
            {
                return;
            }

            try
            {
                var info = new FileInfo(logPath);
                if (info.Exists && info.Length >= MaximumLifecycleLogBytes)
                {
                    string rotated = logPath + ".1";
                    if (File.Exists(rotated))
                    {
                        File.Delete(rotated);
                    }

                    File.Move(logPath, rotated);
                }

                File.AppendAllText(
                    logPath,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0:O}\t{1}\t{2}{3}",
                        DateTimeOffset.UtcNow,
                        eventName,
                        detail,
                        Environment.NewLine));
            }
            catch (IOException)
            {
                // Diagnostics must never prevent MusicBee from loading or closing.
            }
            catch (UnauthorizedAccessException)
            {
                // Diagnostics must never prevent MusicBee from loading or closing.
            }
        }
    }
}
