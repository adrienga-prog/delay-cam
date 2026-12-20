using System.Globalization;
using Android.Hardware.Camera2;
using Delay_Cam.Services.Logging;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Diagnostic Camera2 : traduit les objets du HAL en lignes lisibles pour
    /// <c>camera.log</c>.
    ///
    /// Trois niveaux :
    ///  1. **identité de l'objectif** — quelle caméra est ouverte, combien de capteurs
    ///     physiques elle regroupe, focales/ouvertures de chacun (c'est ce qui explique
    ///     pourquoi un téléphone « zoome » en changeant d'objectif) ;
    ///  2. **réglages de base** — dump complet des clés de la requête de capture
    ///     (exposition, ISO, balance des blancs, autofocus, cadence AE…) ;
    ///  3. **retour du capteur** — état AE/AF/AWB, ISO et temps d'exposition réels,
    ///     état mécanique de l'objectif, et l'**objectif physique actif** quand le HAL
    ///     bascule d'objectif pendant un zoom.
    ///
    /// Tout est défensif : une capacité absente ou illisible ne doit jamais interrompre
    /// le pipeline, d'où les `try/catch` par bloc.
    /// </summary>
    internal static class CameraDiagnostics
    {
        /// <summary>
        /// Clé de l'objectif physique actif (API 29+). Construite à la main plutôt que
        /// par un champ du binding : le nom est stable, l'API ne l'est pas.
        /// </summary>
        private static readonly CaptureResult.Key? ActivePhysicalIdKey =
            OperatingSystem.IsAndroidVersionAtLeast(29)
                ? new CaptureResult.Key(
                    "android.logicalMultiCamera.activePhysicalId",
                    Java.Lang.Class.FromType(typeof(Java.Lang.String)))
                : null;

        internal static LogChannel Log => LogHub.Camera;

        // ---------------------------------------------------------------- inventaire

        /// <summary>Liste toutes les caméras du téléphone avec leur face et leurs capteurs.</summary>
        public static void LogInventory(CameraManager manager)
        {
            try
            {
                var ids = manager.GetCameraIdList();
                if (ids == null || ids.Length == 0)
                {
                    Log.Warn("Aucune caméra exposée par le système");
                    return;
                }

                Log.Info($"Caméras exposées : {ids.Length} → {string.Join(", ", ids)}");

                foreach (var id in ids)
                {
                    try
                    {
                        var characteristics = manager.GetCameraCharacteristics(id);
                        if (characteristics == null) continue;

                        int? facing = Int(characteristics.Get(CameraCharacteristics.LensFacing));

                        // PhysicalCameraIds n'existe qu'à partir d'Android 9 (API 28).
                        var physical = OperatingSystem.IsAndroidVersionAtLeast(28)
                            ? characteristics.PhysicalCameraIds
                            : null;

                        Log.Info(
                            $"  caméra {id} : {FacingName(facing)}, " +
                            $"niveau {HardwareLevelName(Int(characteristics.Get(CameraCharacteristics.InfoSupportedHardwareLevel)))}" +
                            (physical != null && physical.Count > 0
                                ? $", capteurs physiques [{string.Join(", ", physical)}]"
                                : string.Empty));
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"  caméra {id} : caractéristiques illisibles ({ex.Message})");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Inventaire caméra impossible : {ex.Message}");
            }
        }

        // ------------------------------------------------------- identité de l'objectif

        /// <summary>
        /// Dump de l'objectif utilisé : face, capteur, optique, et — pour une caméra
        /// logique — la liste des capteurs physiques avec leur focale et leur ouverture.
        /// </summary>
        public static void LogLensIdentity(
            CameraManager manager,
            string cameraId,
            CameraCharacteristics characteristics,
            string reason)
        {
            Log.Section($"OBJECTIF — {reason}");

            try
            {
                int? facing = Int(characteristics.Get(CameraCharacteristics.LensFacing));
                int? hardware = Int(characteristics.Get(CameraCharacteristics.InfoSupportedHardwareLevel));
                int? sync = Int(characteristics.Get(CameraCharacteristics.SyncMaxLatency));
                int? orientation = Int(characteristics.Get(CameraCharacteristics.SensorOrientation));

                Log.Info($"Caméra {cameraId} · face {FacingName(facing)} · niveau {HardwareLevelName(hardware)}");
                Log.Info(
                    $"Capteur : orientation {orientation?.ToString() ?? "?"}°, " +
                    $"taille active {Size(characteristics.Get(CameraCharacteristics.SensorInfoActiveArraySize))}, " +
                    $"matrice {Size(characteristics.Get(CameraCharacteristics.SensorInfoPixelArraySize))}, " +
                    $"taille physique {SizeF(characteristics.Get(CameraCharacteristics.SensorInfoPhysicalSize))}");
                Log.Info(
                    $"Optique : focales [{Floats(characteristics.Get(CameraCharacteristics.LensInfoAvailableFocalLengths))}] mm, " +
                    $"ouvertures [{Floats(characteristics.Get(CameraCharacteristics.LensInfoAvailableApertures))}], " +
                    $"mise au point mini {Float(characteristics.Get(CameraCharacteristics.LensInfoMinimumFocusDistance))} dioptries");
                Log.Info($"Flash : {Bool(characteristics.Get(CameraCharacteristics.FlashInfoAvailable))} · " +
                         $"latence de synchronisation max : {sync?.ToString() ?? "?"} images");
                Log.Info($"Modes AF [{Ints(characteristics.Get(CameraCharacteristics.ControlAfAvailableModes))}] · " +
                         $"modes AE [{Ints(characteristics.Get(CameraCharacteristics.ControlAeAvailableModes))}] · " +
                         $"modes AWB [{Ints(characteristics.Get(CameraCharacteristics.ControlAwbAvailableModes))}]");
                Log.Info($"Zoom : recadrage max {Float(characteristics.Get(CameraCharacteristics.ScalerAvailableMaxDigitalZoom))} · " +
                         $"plage zoomRatio {(OperatingSystem.IsAndroidVersionAtLeast(30) ? RangeText(characteristics.Get(CameraCharacteristics.ControlZoomRatioRange)) : "n/a (API < 30)")}");
                Log.Info($"Capacités de requête [{Ints(characteristics.Get(CameraCharacteristics.RequestAvailableCapabilities))}]");

                LogPhysicalLenses(manager, cameraId, characteristics);
            }
            catch (Exception ex)
            {
                Log.Warn($"Identité de l'objectif illisible : {ex.Message}");
            }
        }

        /// <summary>
        /// Caméra logique : chaque capteur physique a sa focale, donc « quel objectif »
        /// se lit ici. C'est la réponse à « sur quel objectif suis-je ? » quand le HAL
        /// ne publie pas <c>activePhysicalId</c>.
        /// </summary>
        private static void LogPhysicalLenses(
            CameraManager manager,
            string cameraId,
            CameraCharacteristics characteristics)
        {
            try
            {
                var physicalIds = OperatingSystem.IsAndroidVersionAtLeast(28)
                    ? characteristics.PhysicalCameraIds
                    : null;

                if (physicalIds == null || physicalIds.Count == 0)
                {
                    Log.Info("Caméra simple capteur (aucun objectif physique annexe)");
                    return;
                }

                Log.Info($"Caméra logique : {physicalIds.Count} capteur(s) physique(s) → " +
                         $"[{string.Join(", ", physicalIds)}]");

                foreach (var physicalId in physicalIds)
                {
                    try
                    {
                        var chars = manager.GetCameraCharacteristics(physicalId);
                        if (chars == null)
                        {
                            Log.Info($"  capteur {physicalId} : caractéristiques indisponibles");
                            continue;
                        }

                        Log.Info(
                            $"  capteur {physicalId} : focales " +
                            $"[{Floats(chars.Get(CameraCharacteristics.LensInfoAvailableFocalLengths))}] mm, " +
                            $"ouvertures [{Floats(chars.Get(CameraCharacteristics.LensInfoAvailableApertures))}], " +
                            $"matrice {Size(chars.Get(CameraCharacteristics.SensorInfoPixelArraySize))}, " +
                            $"niveau {HardwareLevelName(Int(chars.Get(CameraCharacteristics.InfoSupportedHardwareLevel)))}");
                    }
                    catch (Exception ex)
                    {
                        Log.Warn($"  capteur {physicalId} illisible : {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Capteurs physiques illisibles pour {cameraId} : {ex.Message}");
            }
        }
        // ------------------------------------------------------- réglages de la requête

        /// <summary>
        /// Dump **complet** des clés de la requête de capture : c'est le « réglage de
        /// base de l'APN » tel qu'il part vers le HAL (modes AE/AF/AWB, cadence,
        /// exposition, stabilisation, rotation, zoom…).
        ///
        /// À écrire une fois par session : c'est verbeux (~30 lignes) mais c'est la
        /// référence à laquelle comparer un comportement inattendu.
        /// </summary>
        public static void LogRequestSettings(CaptureRequest.Builder request, string phase)
        {
            try
            {
                // Les clés ne sont lisibles que sur la requête **construite** : le builder
                // n'en expose aucune. On construit donc une fois pour le diagnostic.
                var snapshot = request.Build();
                var keys = snapshot?.Keys;

                if (snapshot == null || keys == null)
                {
                    Log.Warn($"{phase} : la requête n'expose aucune clé (Build() vide ?)");
                    return;
                }

                var lines = new List<string>();

                foreach (var entry in keys)
                {
                    if (entry is not CaptureRequest.Key key)
                    {
                        continue;
                    }

                    string value;
                    try
                    {
                        value = DescribeValue(snapshot.Get(key));
                    }
                    catch (Exception ex)
                    {
                        value = $"<illisible : {ex.Message}>";
                    }

                    lines.Add($"{key.Name} = {value}");
                }

                Log.Info($"{phase} : {lines.Count} paramètres effectifs" +
                         (Log.IsDebugEnabled ? string.Empty : " (détail par clé visible en build Debug)"));

                if (lines.Count == 0)
                {
                    Log.Warn($"{phase} : aucune clé exploitable — " +
                             "la collection renvoyée par CaptureRequest.Keys n'a pas le type attendu");
                }

                // Le détail clé par clé (~90 lignes) n'est écrit qu'en Debug : c'est la
                // référence pour un diagnostic fin, pas du bruit de production.
                foreach (var line in lines)
                {
                    Log.Debug("    " + line);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Dump de la requête impossible ({phase}) : {ex.Message}");
            }
        }

        // -------------------------------------------------------- retour du capteur

        /// <summary>Valeurs lues dans un résultat de capture, prêtes à être résumées.</summary>
        internal sealed class SensorSnapshot
        {
            public int AeState { get; set; } = -1;
            public int AfState { get; set; } = -1;
            public int AwbState { get; set; } = -1;
            public int LensState { get; set; } = -1;
            public int Iso { get; set; }
            public long ExposureNs { get; set; }
            public string? PhysicalId { get; set; }

            /// <summary>Résumé d'une ligne, pour la pulsation périodique.</summary>
            public string Describe() =>
                $"AE {AeStateName(AeState)} · AF {AfStateName(AfState)} · AWB {AwbStateName(AwbState)} · " +
                $"objectif {LensStateName(LensState)} · ISO {Iso} · " +
                $"expo {ExposureNs / 1_000_000.0:0.0} ms · capteur actif {PhysicalId ?? "n/a"}";
        }

        /// <summary>Remplit un instantané à partir d'un résultat (aucune allocation hors chaînes).</summary>
        public static void ReadSnapshot(CaptureResult result, SensorSnapshot into)
        {
            try
            {
                into.AeState = Int(result.Get(CaptureResult.ControlAeState)) ?? -1;
                into.AfState = Int(result.Get(CaptureResult.ControlAfState)) ?? -1;
                into.AwbState = Int(result.Get(CaptureResult.ControlAwbState)) ?? -1;
                into.LensState = Int(result.Get(CaptureResult.LensState)) ?? -1;
                into.Iso = Int(result.Get(CaptureResult.SensorSensitivity)) ?? 0;
                into.ExposureNs = Long(result.Get(CaptureResult.SensorExposureTime)) ?? 0;

                if (ActivePhysicalIdKey != null)
                {
                    into.PhysicalId = result.Get(ActivePhysicalIdKey)?.ToString();
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Instantané du résultat illisible : {ex.Message}");
            }
        }

        /// <summary>Identifiant de l'objectif physique actif (null si le HAL ne le publie pas).</summary>
        public static string? ReadActivePhysicalId(CaptureResult result)
        {
            if (ActivePhysicalIdKey == null) return null;

            try
            {
                return result.Get(ActivePhysicalIdKey)?.ToString();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Dump détaillé d'un résultat de capture (niveau Debug).</summary>
        public static void LogResultSnapshot(CaptureResult result, string phase)
        {
            try
            {
                var snapshot = new SensorSnapshot();
                ReadSnapshot(result, snapshot);

                // CONTROL_ZOOM_RATIO n'existe qu'à partir d'Android 11 (API 30).
                string zoom = OperatingSystem.IsAndroidVersionAtLeast(30)
                    ? Float(result.Get(CaptureResult.ControlZoomRatio))
                    : "n/a";

                Log.Debug($"{phase} : {snapshot.Describe()} · zoom {zoom} · " +
                          $"durée de frame {Long(result.Get(CaptureResult.SensorFrameDuration))} ns · " +
                          $"séquence {result.SequenceId}");
            }
            catch (Exception ex)
            {
                Log.Warn($"Résultat de capture illisible ({phase}) : {ex.Message}");
            }
        }

        // ------------------------------------------------------------ erreurs du HAL

        /// <summary>Traduction d'un code d'erreur caméra, avec la cause probable.</summary>
        public static string DescribeCameraError(CameraError error) => error switch
        {
            CameraError.CameraInUse =>
                "caméra déjà utilisée par une autre application (appareil photo, visio, autre instance)",
            CameraError.MaxCamerasInUse =>
                "trop de caméras ouvertes pour cet appareil (une autre appli en utilise déjà une)",
            CameraError.CameraDisabled =>
                "caméra désactivée par le système (politique d'entreprise, mode restreint ou blocage constructeur)",
            CameraError.CameraDevice =>
                "erreur matérielle du capteur : le périphérique doit être rouvert",
            CameraError.CameraService =>
                "le service caméra du système a échoué (redémarrage du service ou du téléphone nécessaire)",
            _ => $"erreur caméra inconnue ({error})"
        };

        /// <summary>Détail d'un échec de capture (une requête rejetée par le HAL).</summary>
        public static string DescribeCaptureFailure(CaptureFailure failure)
        {
            try
            {
                return $"raison {failure.Reason}, séquence {failure.SequenceId}, image {failure.FrameNumber}";
            }
            catch (Exception ex)
            {
                return $"détail indisponible ({ex.Message})";
            }
        }

        // ------------------------------------------------------------------ lecture

        private static int? Int(Java.Lang.Object? value)
        {
            try
            {
                return value switch
                {
                    Java.Lang.Integer i => i.IntValue(),
                    Java.Lang.Long l => (int)l.LongValue(),
                    Java.Lang.Short s => s.ShortValue(),
                    Java.Lang.Byte b => b.ByteValue(),
                    _ => null
                };
            }
            catch
            {
                return null;
            }
        }

        private static long? Long(Java.Lang.Object? value)
        {
            try
            {
                return value switch
                {
                    Java.Lang.Long l => l.LongValue(),
                    Java.Lang.Integer i => i.IntValue(),
                    _ => null
                };
            }
            catch
            {
                return null;
            }
        }

        private static string Float(Java.Lang.Object? value)
        {
            try
            {
                return value is Java.Lang.Float f
                    ? f.FloatValue().ToString("0.###", CultureInfo.InvariantCulture)
                    : "n/a";
            }
            catch
            {
                return "n/a";
            }
        }

        private static string Bool(Java.Lang.Object? value)
        {
            try
            {
                return value is Java.Lang.Boolean b ? (b.BooleanValue() ? "oui" : "non") : "n/a";
            }
            catch
            {
                return "n/a";
            }
        }

        private static string Size(Java.Lang.Object? value)
        {
            try
            {
                return value is global::Android.Util.Size size
                    ? $"{size.Width}x{size.Height}"
                    : "n/a";
            }
            catch
            {
                return "n/a";
            }
        }

        private static string SizeF(Java.Lang.Object? value)
        {
            try
            {
                return value is global::Android.Util.SizeF size
                    ? $"{size.Width:0.##}x{size.Height:0.##} mm"
                    : "n/a";
            }
            catch
            {
                return "n/a";
            }
        }

        private static string RangeText(Java.Lang.Object? value)
        {
            try
            {
                return value is global::Android.Util.Range range
                    ? $"[{range.Lower}, {range.Upper}]"
                    : "n/a";
            }
            catch
            {
                return "n/a";
            }
        }

        private static string Floats(Java.Lang.Object? value) =>
            value == null ? "n/a" : DescribeArray(value, "0.###");

        private static string Ints(Java.Lang.Object? value) =>
            value == null ? "n/a" : DescribeArray(value, null);

        /// <summary>
        /// Contenu d'une valeur tableau (focales, ouvertures, modes…).
        ///
        /// Une clé Camera2 renvoie toujours un <c>Java.Lang.Object</c> : pour un tableau
        /// Java il faut passer par la réflexion (<c>java.lang.reflect.Array</c>), sinon on
        /// n'obtiendrait que <c>[F@3f2a1b</c> — inutilisable dans un journal.
        /// </summary>
        private static string DescribeArray(Java.Lang.Object value, string? numberFormat)
        {
            try
            {
                if (value.Class?.IsArray != true)
                {
                    return DescribeScalar(value, numberFormat);
                }

                int length = global::Java.Lang.Reflect.Array.GetLength(value);
                var parts = new List<string>(length);

                for (int i = 0; i < length; i++)
                {
                    var item = global::Java.Lang.Reflect.Array.Get(value, i);
                    parts.Add(item == null ? "null" : DescribeScalar(item, numberFormat));
                }

                return parts.Count == 0 ? "(vide)" : string.Join(", ", parts);
            }
            catch (Exception ex)
            {
                return $"<illisible : {ex.Message}>";
            }
        }

        private static string DescribeScalar(Java.Lang.Object value, string? numberFormat)
        {
            switch (value)
            {
                case Java.Lang.Float f when numberFormat != null:
                    return f.FloatValue().ToString(numberFormat, CultureInfo.InvariantCulture);
                case Java.Lang.Integer i when numberFormat != null:
                    return i.IntValue().ToString(CultureInfo.InvariantCulture);
                default:
                    return value.ToString() ?? "?";
            }
        }

        /// <summary>Valeur d'une clé de requête, rendue lisible quelle que soit sa classe Java.</summary>
        public static string DescribeValue(Java.Lang.Object? value)
        {
            if (value == null) return "null";

            // Un tableau Java se présente comme un Java.Lang.Object opaque : on le décrit
            // via la réflexion avant tout autre test.
            if (value.Class?.IsArray == true)
            {
                return DescribeArray(value, null);
            }

            try
            {
                switch (value)
                {
                    case Java.Lang.String text:
                        return text.ToString() ?? string.Empty;
                    case Java.Lang.Boolean boolean:
                        return boolean.BooleanValue() ? "true" : "false";
                    case Java.Lang.Integer integer:
                        return integer.IntValue().ToString(CultureInfo.InvariantCulture);
                    case Java.Lang.Long l:
                        return l.LongValue().ToString(CultureInfo.InvariantCulture);
                    case Java.Lang.Float f:
                        return f.FloatValue().ToString("0.###", CultureInfo.InvariantCulture);
                    case global::Android.Util.Range range:
                        return $"[{range.Lower}, {range.Upper}]";
                    case global::Android.Graphics.Rect rect:
                        return $"rect({rect.Left},{rect.Top} → {rect.Right},{rect.Bottom})";
                    case global::Android.Util.Size size:
                        return $"{size.Width}x{size.Height}";
                    case global::Android.Util.SizeF sizeF:
                        return $"{sizeF.Width:0.##}x{sizeF.Height:0.##}";
                    default:
                        return value.ToString() ?? value.Class?.Name ?? "?";
                }
            }
            catch (Exception ex)
            {
                return $"<illisible : {ex.Message}>";
            }
        }

        // ------------------------------------------------------------------- noms

        private static string FacingName(int? facing) => facing switch
        {
            0 => "frontale",
            1 => "arrière",
            2 => "externe",
            _ => "inconnue"
        };

        private static string HardwareLevelName(int? level) => level switch
        {
            0 => "LIMITED",
            1 => "FULL",
            2 => "LEGACY",
            3 => "LEVEL_3",
            4 => "EXTERNAL",
            _ => level?.ToString() ?? "?"
        };

        private static string AeStateName(int state) => state switch
        {
            0 => "inactif",
            1 => "recherche",
            2 => "convergé",
            3 => "verrouillé",
            4 => "flash requis",
            5 => "pré-capture",
            _ => "n/a"
        };

        private static string AfStateName(int state) => state switch
        {
            0 => "inactif",
            1 => "balayage passif",
            2 => "netteté passive",
            3 => "balayage actif",
            4 => "verrouillé net",
            5 => "verrouillé flou",
            6 => "flou passif",
            _ => "n/a"
        };

        private static string AwbStateName(int state) => state switch
        {
            0 => "inactif",
            1 => "recherche",
            2 => "convergé",
            3 => "verrouillé",
            _ => "n/a"
        };

        private static string LensStateName(int state) => state switch
        {
            0 => "stationnaire",
            1 => "en mouvement",
            _ => "n/a"
        };
    }
}
