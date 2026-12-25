using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Streams;

// A small window that opens the share sheet of Windows with something in it, for tools/acceptance/windows_store_ci.py.
//   ShareSource <log> <text | link | picture | files> <text, address or paths>
// What happens goes into the log, line by line. The window closes when the share is over.
internal static class Program
{
    static string s_log = "";
    static readonly object Gate = new();

    [STAThread]
    static void Main(string[] args)
    {
        var (kind, what) = (args[1], args[2..]);
        s_log = args[0];
        Application.EnableVisualStyles();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var window = new Form { Text = "Share source", ClientSize = new(520, 220), StartPosition = FormStartPosition.CenterScreen };
        window.Controls.Add(new Label { Text = $"{kind}\n{string.Join('\n', what)}", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter });
        window.Shown += async (_, _) =>
        {
            window.Activate();
            try
            {
                var data = await PackageAsync(kind, what);
                data.ShareCompleted += (_, e) => End("completed by " + e.ShareTarget.AppUserModelId);
                data.ShareCanceled += (_, _) => End("canceled");
                ShowSheet(window.Handle, data);
            }
            catch (Exception e) { End("failed: " + e); }
        };
        Application.Run(window);

        void End(string line)
        {
            Say(line);
            window.BeginInvoke(window.Close);
        }

        void ShowSheet(IntPtr handle, DataPackage data)
        {
            Say("sheet supported: " + DataTransferManager.IsSupported());
            var manager = DataTransferManagerInterop.GetForWindow(handle);
            window.Tag = manager; // for as long as the window is there
            manager.DataRequested += (_, e) =>
            {
                Say("content requested");
                e.Request.Data = data;
            };
            manager.TargetApplicationChosen += (_, e) => Say("chosen: " + e.ApplicationName);
            DataTransferManagerInterop.ShowShareUIForWindow(handle);
            Say("asked for the sheet");
        }
    }

    static async Task<DataPackage> PackageAsync(string kind, string[] what)
    {
        var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        data.Properties.Title = "Shared for a test";
        data.Properties.ApplicationName = "Share source";
        switch (kind)
        {
            case "text": data.SetText(what[0]); break;
            case "link": data.SetWebLink(new Uri(what[0])); break;
            case "picture": data.SetBitmap(RandomAccessStreamReference.CreateFromFile(await StorageFile.GetFileFromPathAsync(what[0]))); break;
            case "files":
                var files = new List<IStorageItem>();
                foreach (var path in what) files.Add(await StorageFile.GetFileFromPathAsync(path));
                data.SetStorageItems(files);
                break;
            default: throw new ArgumentException("nothing to share: " + kind);
        }
        return data;
    }

    /// <summary>Events come on threads of their own.</summary>
    static void Say(string line)
    {
        lock (Gate) File.AppendAllText(s_log, line + Environment.NewLine);
    }
}
