using BitDo.Manager;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;

internal static partial class Program
{
    private sealed class UpdateHandler : HttpMessageHandler
    {
        internal bool Missing, Corrupt;
        internal string Release = """
            {"tag_name":"v1.0.0","draft":false,"prerelease":false,"assets":[
                {"name":"8BitDoManager-1.0.0-win-x64.msi","state":"uploaded"},
                {"name":"8BitDoManager-1.0.0-win-x64-portable.zip","state":"uploaded"},
                {"name":"SHA256SUMS.txt","state":"uploaded"}
            ]}
            """;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            if (uri.Host == "api.github.com")
            {
                Verify(request.Method == HttpMethod.Get &&
                    uri.AbsoluteUri == "https://api.github.com/repos/KirillShchetinnikov/8BitDoManager/releases/latest" &&
                    request.Headers.Authorization == null, "anonymous check against the public repository");
                return Task.FromResult(new HttpResponseMessage(Missing ? HttpStatusCode.NotFound : HttpStatusCode.OK)
                    { Content = new StringContent(Release) });
            }
            if (uri.AbsolutePath.EndsWith(".dat"))
                return Task.FromResult(new HttpResponseMessage { Content = new StringContent(Corrupt ? "abd" : "abc") });
            Verify(request.Method == HttpMethod.Post && uri.Query == "?firmware_type=82&beta=0", "Retro 108 stable catalog");
            var row = new
            {
                firmware_type = 82, beta = 0, exists = true, fileName = "Retro Keyboard 108",
                fileSize = 3, file_version = "1.16", created_at = "2024-12-09", readme_en = "Factory",
                fileURL = "https://support.8bitdo.com/bd-uploads/files/old/1.dat", md5 = "900150983cd24fb0d6963f7d28e17f72"
            };
            var data = new[] { row, row with { beta = 1 }, row with { firmware_type = 83 },
                row with { fileURL = "https://example.invalid/bd-uploads/files/a.dat" } };
            return Task.FromResult(new HttpResponseMessage
                { Content = new StringContent(JsonSerializer.Serialize(new { code = 200, data })) });
        }
    }

    private static async Task OnlineCatalogCheck()
    {
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { MaxResponseContentBufferSize = 4194304, Timeout = TimeSpan.FromSeconds(25) };
        var updates = new Updates(client);
        Console.WriteLine($"GitHub: {(await updates.LatestAsync(default))?.Version.ToString() ?? "unavailable"}");
        var files = await updates.CatalogAsync(default);
        string folder = Directory.CreateTempSubdirectory("Catalog").FullName;
        try
        {
            foreach (var file in files.Where(f => f.Version.ToString() is "1.13" or "1.15"))
            {
                var result = await updates.ArchiveAsync(file, folder, default);
                Console.WriteLine($"{file} {Path.GetFileName(result.Path)} MD5 mismatch: {result.Mismatch}");
            }
            Verify(Directory.EnumerateFiles(folder).Count() == 2, "live 1.13 and 1.15 archive");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static async Task MaintenancePreview(string output)
    {
        Directory.CreateDirectory(output);
        foreach (bool dark in new[] { false, true })
        {
            var settings = new Preferences(Dark: dark, English: dark);
            var owner = new MainWindow(settings, () => [], (_, _) => throw new Exception());
            var view = new MaintenanceWindow(owner, settings, new ManagerLog(output));
            view.Versions.ItemsSource = new[] { new FirmwareFile(new Version(1, 15), "2026-03-31",
                "1. Fixed the issue of abnormal Bluetooth sleep wake-up. 2. Fixed the issue where mouse buttons could not be used when connected via 2.4G.", new Uri("https://example.invalid"), 1, "") };
            view.Versions.SelectedIndex = 0;
            await RenderWindowAsync(view, output, dark ? "dark" : "light", 680, 650);
            view.Close();
            owner.Close();
        }
    }

    private static async Task MaintenanceChecks()
    {
        string folder = Directory.CreateTempSubdirectory("Maintenance").FullName;
        try
        {
            var installed = Path.Combine(folder, "Programs", "8BitDoManager");
            var portable = Path.Combine(folder, "Portable");
            Verify(ManagerPaths.Resolve(installed + "\\", folder) == Path.Combine(folder, "8BitDoManager") &&
                ManagerPaths.Resolve(portable, folder) == portable, "separate MSI and portable data");
            var path = Path.Combine(portable, "Actions.json");
            var store = new ActionStore(path);
            store.Save(ActionSettings.Empty);
            Verify(store.Load().Active == "Default", "portable actions round trip");
            using (var large = File.OpenWrite(path)) large.SetLength(4194305);
            try { store.Load(); throw new Exception("Oversized actions accepted"); }
            catch (InvalidDataException) { Verify(true, "oversized import refused"); }
            var settings = JsonSerializer.Deserialize<Preferences>("""{"Dark":true}""")!;
            Verify(settings.Dark && !settings.ToTray && !settings.StartHidden && !settings.UseAppIcon && settings.LogLevel == 0, "old preferences");
            var log = new ManagerLog(folder);
            log.Write(0, "Off", new IOException());
            log.Write(1, "Event");
            Verify(!File.Exists(log.FileName), "diagnostic levels");
            log.Write(1, "Read", new IOException("secret"));
            var entry = File.ReadAllText(log.FileName);
            Verify(entry.Contains("IOException") && !entry.Contains("secret"), "no exception payload in log");
            File.WriteAllBytes(log.FileName, new byte[524288]);
            log.Write(2, "Resume");
            Verify(File.Exists(log.FileName + ".1") && File.ReadAllText(log.FileName).Contains("Resume"), "log rotation");
            Preferences? saved = null;
            var owner = new MainWindow(settings, () => [], (_, _) => throw new Exception(), save: p => saved = p);
            var view = new MaintenanceWindow(owner, settings, log);
            view.Sections.SelectedItem = view.UpdatesTab;
            var content = (FrameworkElement)view.Content;
            content.Measure(new Size(680, 650));
            content.Arrange(new Rect(0, 0, 680, 650));
            content.UpdateLayout();
            Verify(view.CheckApp.ActualWidth > 0 && !view.Download.IsEnabled && view.Level.SelectedIndex == 0,
                "maintenance controls before catalog");
            Verify(view.TrayIconMode.SelectedIndex == 0 && view.TrayIconMode.Items.Count == 2, "default battery tray icon");
            view.Close();
            var appIcon = settings with { UseAppIcon = true, English = true };
            var restored = JsonSerializer.Deserialize<Preferences>(JsonSerializer.Serialize(appIcon))!;
            var english = new MaintenanceWindow(owner, restored, log);
            Verify(english.TrayIconMode.SelectedItem is "Application icon", "persist and localize tray icon selection");
            english.Close();
            Verify(owner.SaveMaintenance(settings with { StartHidden = true, ToTray = true }) &&
                saved is { Dark: true, StartHidden: true, ToTray: true }, "maintenance keeps appearance");
            owner.Close();
            using var handler = new UpdateHandler();
            using var client = new HttpClient(handler);
            var updates = new Updates(client);
            Verify(await updates.LatestAsync(default) == new AppRelease(new Version(1, 0, 0),
                "https://github.com/KirillShchetinnikov/8BitDoManager/releases/tag/v1.0.0"), "GitHub release tag and page");
            Verify(Updates.Available(Updates.Current) == Updates.DisplayVersion.Contains('-') &&
                !Updates.Available(null) && !Updates.Available(new Version(0, 9, 3)), "stable replaces RC only");
            var completeRelease = handler.Release;
            handler.Release = completeRelease.Replace("\"prerelease\":false", "\"prerelease\":true");
            Verify(await updates.LatestAsync(default) == null, "skip preview");
            handler.Release = completeRelease.Replace("\"draft\":false", "\"draft\":true");
            Verify(await updates.LatestAsync(default) == null, "skip draft");
            handler.Release = completeRelease.Replace("8BitDoManager-1.0.0-win-x64-portable.zip", "source.zip");
            Verify(await updates.LatestAsync(default) == null, "skip release without the portable build");
            handler.Release = """{"tag_name":"vv1.0.0"}""";
            try { await updates.LatestAsync(default); throw new Exception("Invalid release tag"); }
            catch (InvalidDataException) { Verify(true, "reject malformed tag"); }
            handler.Missing = true;
            Verify(await updates.LatestAsync(default) == null, "unpublished release");
            Verify(Updates.DeviceVersion("1.1.5r") == new Version(1, 15) && Updates.DeviceVersion(null) == null,
                "firmware version and unknown receiver");
            var file = (await updates.CatalogAsync(default)).Single();
            Verify(file.Notes == "Factory", "only stable Retro 108 files from vendor");
            var result = await updates.ArchiveAsync(file, folder, default);
            Verify(File.ReadAllText(result.Path) == "abc" && !result.Mismatch &&
                await updates.ArchiveAsync(file, folder, default) == result, "idempotent archive");
            handler.Corrupt = true;
            try { await updates.ArchiveAsync(file, folder, default); throw new Exception("bad checksum accepted"); }
            catch (InvalidDataException) { }
            Verify(File.ReadAllText(result.Path) == "abc" && !Directory.EnumerateFiles(folder, "*.tmp").Any(),
                "invalid data leaves existing archive intact");
        }
        finally { Directory.Delete(folder, true); }
    }
}
