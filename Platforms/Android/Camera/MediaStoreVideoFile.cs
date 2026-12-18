using Android.Content;
using Android.OS;
using Android.Provider;
using Delay_Cam.Services;
using AndroidUri = Android.Net.Uri;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Cible de sortie d'une vidéo via **MediaStore** (API 29+).
    ///
    /// Écrire directement dans <c>/storage/emulated/0/DCIM/Camera</c> avec `java.io.File`
    /// est refusé en stockage scopé dès qu'un fichier homonyme existe (même invisible pour
    /// l'application, par exemple laissé par une installation précédente) :
    /// `open failed: EACCES (Permission denied)` au démarrage de l'encodeur.
    ///
    /// MediaStore crée l'entrée en attente (`is_pending = 1`), fournit un descripteur de
    /// fichier exploitable par `MediaMuxer(FileDescriptor)`, puis publie le média
    /// (`is_pending = 0`) — il apparaît alors dans la galerie, sans scan supplémentaire.
    /// </summary>
    internal sealed class MediaStoreVideoFile
    {
        private readonly Context _context;
        private readonly AndroidUri _uri;

        public string DisplayName { get; }
        public ParcelFileDescriptor Descriptor { get; }

        private bool _finished;

        private MediaStoreVideoFile(Context context, AndroidUri uri, string displayName, ParcelFileDescriptor descriptor)
        {
            _context = context;
            _uri = uri;
            DisplayName = displayName;
            Descriptor = descriptor;
        }

        /// <summary>
        /// Crée l'entrée MediaStore et ouvre le fichier en écriture.
        /// Renvoie null si le stockage refuse (l'appelant remonte l'échec à l'utilisateur).
        /// </summary>
        public static MediaStoreVideoFile? Create(Context context, string displayName)
        {
            AndroidUri? uri = null;

            try
            {
                var resolver = context.ContentResolver;
                var collection = MediaStore.Video.Media.ExternalContentUri;
                if (resolver == null || collection == null) return null;

                var values = new ContentValues();
                values.Put("_display_name", displayName);
                values.Put("mime_type", "video/mp4");
                // Chemin relatif dans la collection vidéo : « DCIM/Camera » (pas de
                // global:: dans une interpolation, et la valeur est stable).
                values.Put("relative_path", "DCIM/Camera");
                values.Put("is_pending", 1);

                uri = resolver.Insert(collection, values);
                if (uri == null)
                {
                    AppLog.Error("Encoder",
                        $"Création du média refusée par le stockage (aucune entrée pour {displayName})");
                    return null;
                }

                var descriptor = resolver.OpenFileDescriptor(uri, "w");
                if (descriptor == null)
                {
                    try { resolver.Delete(uri, null, null); } catch { }
                    AppLog.Error("Encoder", $"Ouverture en écriture impossible pour {displayName}");
                    return null;
                }

                return new MediaStoreVideoFile(context, uri, displayName, descriptor);
            }
            catch (Exception ex)
            {
                AppLog.Error("Encoder", $"Création du média impossible : {ex.Message}");
                if (uri != null)
                {
                    try { context.ContentResolver?.Delete(uri, null, null); } catch { }
                }

                return null;
            }
        }

        /// <summary>Publie le média dans la galerie (`is_pending = 0`) et referme le fichier.</summary>
        public void Publish()
        {
            if (_finished) return;
            _finished = true;

            try
            {
                var values = new ContentValues();
                values.Put("is_pending", 0);
                _context.ContentResolver?.Update(_uri, values, null, null);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Encoder", $"Publication du média impossible : {ex.Message}");
            }

            CloseDescriptor();
        }

        /// <summary>Supprime l'entrée (enregistrement vide ou en échec).</summary>
        public void Delete()
        {
            if (_finished) return;
            _finished = true;

            CloseDescriptor();

            try { _context.ContentResolver?.Delete(_uri, null, null); } catch { }
        }

        private void CloseDescriptor()
        {
            try { Descriptor.Close(); } catch { }
        }
    }
}
