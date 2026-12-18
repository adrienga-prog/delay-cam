using Android.Content;
using Android.Provider;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Nommage des vidéos enregistrées : « DelayCam - 01 - 18 Decembre 2024.mp4 ».
    ///
    /// Le premier nombre est le rang de la vidéo dans la journée (01, 02, …). Il est
    /// calculé en interrogeant **MediaStore** (et non le dossier DCIM) : en stockage
    /// scopé, une application ne voit pas les fichiers des autres applications ni ceux
    /// laissés par une installation précédente, et ne peut pas les tronquer — d'où des
    /// échecs `EACCES` et un compteur qui repartait à 01.
    ///
    /// Les mois sont écrits sans accent (nom de fichier sûr, indépendant du clavier et
    /// de la locale de l'appareil).
    /// </summary>
    internal static class VideoFileNaming
    {
        private const string Prefix = "DelayCam - ";

        private static readonly string[] MonthNames =
        {
            "Janvier", "Fevrier", "Mars", "Avril", "Mai", "Juin",
            "Juillet", "Aout", "Septembre", "Octobre", "Novembre", "Decembre"
        };

        /// <summary>
        /// Nom d'affichage d'une nouvelle vidéo. <paramref name="suffix"/> ajoute par
        /// exemple « _ralenti » avant l'extension.
        /// </summary>
        public static string BuildDisplayName(Context context, DateTime when, string? suffix = null)
        {
            string dayPart = $"{when.Day:00} {MonthNames[when.Month - 1]} {when.Year}";
            string tail = string.IsNullOrWhiteSpace(suffix) ? ".mp4" : $"_{suffix}.mp4";

            return $"{Prefix}{NextNumber(context, dayPart):00} - {dayPart}{tail}";
        }

        /// <summary>Numéro suivant pour ce jour (1 s'il n'y a encore aucune vidéo).</summary>
        private static int NextNumber(Context context, string dayPart)
        {
            int highest = 0;

            try
            {
                var resolver = context.ContentResolver;
                var collection = MediaStore.Video.Media.ExternalContentUri;
                if (resolver == null || collection == null) return 1;

                using var cursor = resolver.Query(
                    collection,
                    ["_display_name"],
                    "_display_name LIKE ?",
                    [$"{Prefix}%"],
                    null);

                if (cursor == null) return 1;

                while (cursor.MoveToNext())
                {
                    string? name = cursor.GetString(0);
                    if (string.IsNullOrEmpty(name)) continue;

                    // « DelayCam - 07 - 18 Decembre 2024.mp4 »
                    //   → ["DelayCam", "07", "18 Decembre 2024.mp4"]
                    var parts = name.Split(" - ");
                    if (parts.Length < 3) continue;
                    if (!parts[2].StartsWith(dayPart, StringComparison.Ordinal)) continue;

                    if (int.TryParse(parts[1], out int number) && number > highest)
                    {
                        highest = number;
                    }
                }
            }
            catch
            {
                // MediaStore indisponible : on repart de 1, l'insertion échouera proprement.
            }

            return highest + 1;
        }
    }
}

