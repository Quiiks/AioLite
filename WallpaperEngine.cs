using System.Text.Json;

namespace AioLite;

// lit le dossier des wallpapers Wallpaper Engine (steam workshop)
// on ne copie rien: on renvoie juste le chemin de la video qui est deja sur le pc
// reads the Wallpaper Engine workshop folder, only keeps the "video" wallpapers
public static class WallpaperEngine
{
    static readonly string[] Roots =
    [
        @"C:\Program Files (x86)\Steam\steamapps\workshop\content\431960",
        @"C:\Program Files\Steam\steamapps\workshop\content\431960",
        @"D:\SteamLibrary\steamapps\workshop\content\431960",
        @"E:\SteamLibrary\steamapps\workshop\content\431960",
    ];

    public sealed record WeVideo(string Title, string Video, string? Preview);

    // true si le fichier est dans un dossier Wallpaper Engine
    public static bool IsWallpaperPath(string path) => Roots.Any(r => path.StartsWith(r, StringComparison.OrdinalIgnoreCase));

    // le dossier qui existe sur ce pc (null si Wallpaper Engine n'est pas installe)
    public static string? FindFolder() => Roots.FirstOrDefault(Directory.Exists);

    public static List<WeVideo> Videos()
    {
        var list = new List<WeVideo>();
        var root = FindFolder();
        if (root == null) return list;

        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            // un wallpaper casse ne doit pas bloquer les autres
            try
            {
                var json = Path.Combine(dir, "project.json");
                if (!File.Exists(json)) continue;

                using var doc = JsonDocument.Parse(File.ReadAllText(json));
                var r = doc.RootElement;
                if (!r.TryGetProperty("type", out var type) || !string.Equals(type.GetString(), "video", StringComparison.OrdinalIgnoreCase)) continue;
                if (!r.TryGetProperty("file", out var file) || file.GetString() is not { Length: > 0 } name) continue;

                var video = Path.Combine(dir, name);
                if (!File.Exists(video)) continue;

                var title = r.TryGetProperty("title", out var t) ? t.GetString() : null;
                // l'apercu que Wallpaper Engine met a cote de la video
                var preview = new[] { "preview.jpg", "preview.png", "preview.gif" }
                    .Select(p => Path.Combine(dir, p)).FirstOrDefault(File.Exists);

                list.Add(new WeVideo(string.IsNullOrWhiteSpace(title) ? Path.GetFileName(dir) : title, video, preview));
            }
            catch { }
        }
        return list.OrderBy(w => w.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
