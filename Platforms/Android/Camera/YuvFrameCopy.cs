using AndroidImage = Android.Media.Image;

namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Conversions de frames caméra (YUV_420_888) vers des plans I420 « packés »
    /// (Y puis U puis V, sans padding de ligne).
    ///
    /// Toutes les copies tiennent compte de <c>RowStride</c> et <c>PixelStride</c>
    /// des plans source : c'est indispensable, un plan caméra contient souvent des
    /// octets de remplissage en fin de ligne (image sinon « inclinée »).
    /// </summary>
    internal static class YuvFrameCopy
    {
        public static int I420Size(int width, int height) => width * height * 3 / 2;

        /// <summary>
        /// Réduit l'image source en I420 packé de
        /// <paramref name="dstWidth"/>×<paramref name="dstHeight"/> (aperçu / buffer de délai).
        ///
        /// Même principe que <see cref="CopyToI420"/> : **un seul accès JNI par plan**
        /// (les accès ligne par ligne verrouillaient le buffer graphique à chaque appel et
        /// coûtaient des dizaines de ms par frame, au détriment de la cadence
        /// d'enregistrement), puis échantillonnage en mémoire managée.
        /// </summary>
        /// <param name="source">Image caméra source (YUV_420_888).</param>
        /// <param name="dstWidth">Largeur du buffer I420 de destination.</param>
        /// <param name="dstHeight">Hauteur du buffer I420 de destination.</param>
        /// <param name="destination">Buffer I420 packé à remplir (au moins <see cref="I420Size"/> octets).</param>
        /// <param name="scratch">Tampon de travail, au moins la taille du plus grand plan.</param>
        public static bool DownscaleToI420(
            AndroidImage source,
            int dstWidth,
            int dstHeight,
            byte[] destination,
            byte[] scratch)
        {
            try
            {
                var planes = source.GetPlanes();
                if (planes == null || planes.Length < 3) return false;

                int factorX = source.Width / dstWidth;
                int factorY = source.Height / dstHeight;
                if (factorX < 1 || factorY < 1) return false;

                int ySize = dstWidth * dstHeight;
                int cWidth = dstWidth / 2;
                int cHeight = dstHeight / 2;

                return SamplePlane(planes[0], dstWidth, dstHeight, factorX, factorY, destination, 0, scratch)
                    && SamplePlane(planes[1], cWidth, cHeight, factorX, factorY, destination, ySize, scratch)
                    && SamplePlane(planes[2], cWidth, cHeight, factorX, factorY, destination,
                        ySize + (cWidth * cHeight), scratch);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Lit un plan entier en un appel JNI puis échantillonne (facteurs entiers) vers
        /// la destination.
        /// </summary>
        private static bool SamplePlane(
            AndroidImage.Plane plane,
            int dstWidth,
            int dstHeight,
            int factorX,
            int factorY,
            byte[] destination,
            int destinationOffset,
            byte[] scratch)
        {
            var buffer = plane.Buffer;
            if (buffer == null) return false;

            int rowStride = plane.RowStride;
            int pixelStride = plane.PixelStride;
            if (rowStride <= 0 || pixelStride <= 0) return false;

            // Le buffer d'un plan peut arriver avec une position non nulle — et surtout,
            // une lecture précédente du MÊME plan (copie d'aperçu puis copie d'encodage de
            // la même image) laisse la position en fin de buffer. On repart donc de 0
            // AVANT de mesurer : sinon `remaining` vaut 0 et toutes les frames sont jetées
            // (enregistrement à 0 image, fichier supprimé → « échec de l'enregistrement »).
            buffer.Position(0);
            int remaining = buffer.Remaining();
            if (remaining <= 0 || remaining > scratch.Length) return false;

            buffer.Get(scratch, 0, remaining);

            int write = destinationOffset;

            for (int row = 0; row < dstHeight; row++)
            {
                int index = (row * factorY) * rowStride;
                if (index >= remaining) return false;

                if (pixelStride == 1 && factorX == 1)
                {
                    int available = Math.Min(dstWidth, remaining - index);
                    Buffer.BlockCopy(scratch, index, destination, write, available);
                    write += available;
                }
                else
                {
                    int step = factorX * pixelStride;
                    for (int column = 0; column < dstWidth; column++)
                    {
                        if (index >= remaining) return false;
                        destination[write++] = scratch[index];
                        index += step;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Copie l'image source en I420 packé pleine résolution (pour l'encodeur).
        ///
        /// Lecture en **un seul accès JNI par plan** puis réarrangement en mémoire
        /// managée : les accès ligne par ligne coûtaient ~700 ms par frame 720p sur le
        /// HONOR VKJ-NX9 (verrou de buffer graphique à chaque appel), ce qui bloquait le
        /// thread de capture — l'aperçu se figeait dès le début de l'enregistrement.
        /// </summary>
        /// <param name="scratch">Tampon de travail, au moins la taille du plus grand plan.</param>
        public static bool CopyToI420(AndroidImage source, byte[] destination, byte[] scratch)
        {
            try
            {
                var planes = source.GetPlanes();
                if (planes == null || planes.Length < 3) return false;

                int width = source.Width;
                int height = source.Height;
                int ySize = width * height;
                int cWidth = width / 2;
                int cHeight = height / 2;

                return ReadPlane(planes[0], destination, 0, width, height, scratch)
                    && ReadPlane(planes[1], destination, ySize, cWidth, cHeight, scratch)
                    && ReadPlane(planes[2], destination, ySize + (cWidth * cHeight), cWidth, cHeight, scratch);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Lit un plan complet en un appel JNI, puis recopie les lignes utiles dans la
        /// destination (padding de ligne supprimé, chroma entrelacé dé-stratifié).
        /// </summary>
        private static bool ReadPlane(
            AndroidImage.Plane plane,
            byte[] destination,
            int destinationOffset,
            int dstWidth,
            int dstHeight,
            byte[] scratch)
        {
            var buffer = plane.Buffer;
            if (buffer == null) return false;

            int rowStride = plane.RowStride;
            int pixelStride = plane.PixelStride;
            if (rowStride <= 0 || pixelStride <= 0) return false;

            // Idem pour la copie pleine résolution : la copie d'aperçu a déjà consommé
            // ces plans, donc `Remaining()` vaudrait 0 et CHAQUE frame serait jetée
            // (enregistrement à 0 image). On repositionne avant de mesurer.
            buffer.Position(0);
            int remaining = buffer.Remaining();
            if (remaining <= 0 || remaining > scratch.Length) return false;

            buffer.Get(scratch, 0, remaining);

            int write = destinationOffset;

            for (int row = 0; row < dstHeight; row++)
            {
                int rowStart = row * rowStride;
                if (rowStart >= remaining) return false;

                if (pixelStride == 1)
                {
                    int available = Math.Min(dstWidth, remaining - rowStart);
                    Buffer.BlockCopy(scratch, rowStart, destination, write, available);
                    write += available;
                }
                else
                {
                    int index = rowStart;
                    for (int column = 0; column < dstWidth; column++)
                    {
                        if (index >= remaining) return false;
                        destination[write++] = scratch[index];
                        index += pixelStride;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Écrit un buffer I420 packé dans l'<see cref="AndroidImage"/> d'entrée d'un
        /// encodeur MediaCodec (COLOR_FormatYUV420Flexible). Les stride et pixelStride
        /// de l'encodeur sont respectés (NV12, I420 ou padding).
        /// </summary>
        public static void CopyI420ToImage(byte[] source, int width, int height, AndroidImage destination)
        {
            try
            {
                var planes = destination.GetPlanes();
                if (planes == null || planes.Length < 3) return;

                int ySize = width * height;
                int cSize = ySize / 4;

                WritePlane(source, 0, width, height, planes[0]);
                WritePlane(source, ySize, width / 2, height / 2, planes[1]);
                WritePlane(source, ySize + cSize, width / 2, height / 2, planes[2]);
            }
            catch
            {
                // Un encodeur peut exposer des buffers plus petits que prévu (stride/padding) :
                // on ignore la frame plutôt que de tuer la boucle d'encodage.
            }
        }

        /// <summary>
        /// Description d'une frame caméra pour le diagnostic (dimensions + stride des
        /// plans) : c'est ce qui permet d'identifier une image inexploitable.
        /// </summary>
        public static string Describe(AndroidImage image)
        {
            try
            {
                var planes = image.GetPlanes();
                var builder = new System.Text.StringBuilder();
                builder.Append($"{image.Width}x{image.Height}, ts={image.Timestamp}");

                for (int i = 0; i < (planes?.Length ?? 0); i++)
                {
                    var plane = planes![i];
                    builder.Append(
                        $" | p{i}: rowStride={plane.RowStride}, pixelStride={plane.PixelStride}, " +
                        $"remaining={plane.Buffer?.Remaining() ?? -1}");
                }

                return builder.ToString();
            }
            catch (Exception ex)
            {
                return $"<descriptif indisponible : {ex.Message}>";
            }
        }

        private static bool CopyPlane(
            AndroidImage.Plane plane,
            int sourceWidth,
            byte[] destination,
            int destinationOffset,
            int dstWidth,
            int dstHeight,
            int factorX,
            int factorY,
            byte[] rowScratch)
        {
            var buffer = plane.Buffer;
            if (buffer == null) return false;

            int rowStride = plane.RowStride;
            int pixelStride = plane.PixelStride;
            if (rowStride <= 0 || pixelStride <= 0) return false;

            int usedBytesPerRow = ((sourceWidth - 1) * pixelStride) + 1;
            if (usedBytesPerRow > rowScratch.Length) return false;

            int limit = buffer.Limit();
            int write = destinationOffset;

            // Chemin rapide (aucune réduction, plan contigu) : copie en bloc ligne par
            // ligne. Indispensable en haute cadence : la boucle octet par octet coûterait
            // plusieurs millisecondes par frame à 240 fps.
            if (factorX == 1 && factorY == 1 && pixelStride == 1)
            {
                for (int row = 0; row < dstHeight; row++)
                {
                    int position = row * rowStride;
                    if (position < 0 || position + dstWidth > limit) return false;

                    buffer.Position(position);
                    buffer.Get(destination, destinationOffset + (row * dstWidth), dstWidth);
                }

                return true;
            }

            for (int row = 0; row < dstHeight; row++)
            {
                int position = (row * factorY) * rowStride;
                if (position < 0 || position + usedBytesPerRow > limit) return false;

                buffer.Position(position);
                buffer.Get(rowScratch, 0, usedBytesPerRow);

                int source = 0;
                int sourceStep = factorX * pixelStride;
                for (int column = 0; column < dstWidth; column++)
                {
                    destination[write++] = rowScratch[source];
                    source += sourceStep;
                }
            }

            return true;
        }

        private static void WritePlane(byte[] source, int sourceOffset, int width, int height, AndroidImage.Plane plane)
        {
            var buffer = plane.Buffer;
            if (buffer == null) return;

            int rowStride = plane.RowStride;
            int pixelStride = plane.PixelStride;

            if (pixelStride == 1)
            {
                // Cas nominal (I420 / plan Y) : copie ligne à ligne, padding de ligne géré.
                for (int row = 0; row < height; row++)
                {
                    buffer.Position(row * rowStride);
                    buffer.Put(source, sourceOffset + (row * width), width);
                }
            }
            else
            {
                // Plan entrelacé (NV12/NV21) : un octet sur deux seulement.
                for (int row = 0; row < height; row++)
                {
                    int rowBase = row * rowStride;
                    int sourceRow = sourceOffset + (row * width);
                    for (int column = 0; column < width; column++)
                    {
                        buffer.Put(rowBase + (column * pixelStride), (sbyte)source[sourceRow + column]);
                    }
                }
            }
        }
    }
}
