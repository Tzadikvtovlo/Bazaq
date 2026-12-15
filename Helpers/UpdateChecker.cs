using System;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace Bazaq.Helpers;

public static class UpdateChecker
{
    private const string RepoApiLatestRelease = "https://api.github.com/repos/Tzadikvtovlo/Bazaq/releases/latest";
    private const string RepoReleasesPage = "https://github.com/Tzadikvtovlo/Bazaq/releases";

    public static Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 1, 1, 0);

    public static string CurrentVersionDisplay =>
        $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{Math.Max(0, CurrentVersion.Build)}";

    public static async Task CheckForUpdatesInteractiveAsync(Window? owner)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Bazaq-App/1.1");

            using var resp = await client.GetAsync(RepoApiLatestRelease);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                System.Windows.MessageBox.Show(
                    owner,
                    $"אתה משתמש בגרסה {CurrentVersionDisplay}.\nעדיין לא פורסמה גרסת עדכון חדשה יותר ב-GitHub.",
                    "בדיקת עדכונים — בזק",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            resp.EnsureSuccessStatusCode();
            string json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);

            string tagName = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            string htmlUrl = doc.RootElement.TryGetProperty("html_url", out var urlProp)
                ? (urlProp.GetString() ?? RepoReleasesPage)
                : RepoReleasesPage;
            string body = doc.RootElement.TryGetProperty("body", out var bodyProp)
                ? (bodyProp.GetString() ?? "")
                : "";

            string cleanTag = tagName.TrimStart('v', 'V').Split('-')[0];
            if (Version.TryParse(cleanTag, out Version? latestVer))
            {
                var cur3 = new Version(CurrentVersion.Major, CurrentVersion.Minor, Math.Max(0, CurrentVersion.Build));
                var lat3 = new Version(latestVer.Major, latestVer.Minor, Math.Max(0, latestVer.Build));

                if (lat3 > cur3)
                {
                    string summary = body.Length > 350 ? body[..350] + "..." : body;
                    var res = System.Windows.MessageBox.Show(
                        owner,
                        $"קיימת גרסה חדשה ב-GitHub: {tagName}\nהגרסה המותקנת אצלך: {CurrentVersionDisplay}\n\n{summary}\n\nהאם לפתוח את דף ההורדה בדפדפן?",
                        "עדכון זמין — בזק",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Information);

                    if (res == MessageBoxResult.Yes)
                    {
                        Process.Start(new ProcessStartInfo(htmlUrl) { UseShellExecute = true });
                    }
                    return;
                }
            }

            System.Windows.MessageBox.Show(
                owner,
                $"התוכנה מעודכנת! אתה משתמש בגרסה העדכנית ביותר ({CurrentVersionDisplay}).",
                "בדיקת עדכונים — בזק",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                owner,
                $"לא ניתן לבדוק עדכונים כרגע:\n{ex.Message}",
                "בדיקת עדכונים — בזק",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
