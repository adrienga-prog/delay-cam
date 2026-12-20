namespace Delay_Cam.Platforms.Android.Camera
{
    /// <summary>
    /// Buffer circulaire de frames I420 packées, à capacité fixe et mémoire préallouée.
    ///
    /// - Écriture : thread caméra (une frame toutes les 1/PreviewStoreFps s).
    /// - Lecture   : thread OpenGL (sélection binaire O(log n) de la frame la plus
    ///   proche de « maintenant - délai »).
    ///
    /// Aucune allocation n'est faite après construction : les slots sont réutilisés
    /// en boucle, ce qui supprime la pression GC de l'ancienne implémentation.
    /// </summary>
    internal sealed class DelayFrameRing(int capacity, int frameBytes)
    {
        private readonly object _sync = new();
        private readonly byte[][] _slots = CreateSlots(capacity, frameBytes);
        private readonly long[] _timestamps = new long[capacity];
        private int _writeIndex;
        private int _count;

        public int Capacity => _slots.Length;
        public int FrameBytes { get; } = frameBytes;

        public int Count
        {
            get { lock (_sync) return _count; }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _writeIndex = 0;
                _count = 0;
                Array.Clear(_timestamps);
            }
        }

        /// <summary>Publie une frame (copie dans le prochain slot).</summary>
        public void Publish(byte[] frame, long timestampNs)
        {
            if (frame.Length < FrameBytes) return;

            lock (_sync)
            {
                Buffer.BlockCopy(frame, 0, _slots[_writeIndex], 0, FrameBytes);
                _timestamps[_writeIndex] = timestampNs;

                _writeIndex = (_writeIndex + 1) % _slots.Length;
                if (_count < _slots.Length) _count++;
            }
        }

        /// <summary>Horodatage le plus récent du buffer (0 s'il est vide).</summary>
        public long NewestTimestampNs
        {
            get
            {
                lock (_sync)
                {
                    if (_count == 0) return 0;
                    return _timestamps[LogicalToSlot(_count - 1)];
                }
            }
        }

        /// <summary>Horodatage le plus ancien du buffer (0 s'il est vide).</summary>
        public long OldestTimestampNs
        {
            get
            {
                lock (_sync)
                {
                    if (_count == 0) return 0;
                    return _timestamps[LogicalToSlot(0)];
                }
            }
        }

        /// <summary>
        /// Copie dans <paramref name="destination"/> la frame la plus proche de
        /// <paramref name="targetTimestampNs"/> (la plus récente si la cible est
        /// postérieure au buffer, la plus ancienne si elle est antérieure).
        /// </summary>
        public bool TryCopyFrameAt(long targetTimestampNs, byte[] destination, out long frameTimestampNs)
        {
            frameTimestampNs = 0;
            if (destination.Length < FrameBytes) return false;

            lock (_sync)
            {
                if (_count == 0) return false;

                // FindClosestLogicalIndex() renvoie un index LOGIQUE : il doit être
                // converti en case physique, sinon on lit une autre frame dès que le
                // buffer a bouclé (index logique ≠ index de case).
                int slot = LogicalToSlot(FindClosestLogicalIndex(targetTimestampNs));
                frameTimestampNs = _timestamps[slot];
                Buffer.BlockCopy(_slots[slot], 0, destination, 0, FrameBytes);
                return true;
            }
        }

        /// <summary>
        /// Horodatage de la frame la plus proche de la cible, sans copier les données
        /// (permet au rendu d'éviter une copie inutile si la frame n'a pas changé).
        /// </summary>
        public long GetFrameTimestampAt(long targetTimestampNs)
        {
            lock (_sync)
            {
                if (_count == 0) return 0;

                // Conversion indispensable index logique → case physique : sans elle, la
                // valeur lue reste celle d'une case figée dès que le buffer est plein
                // (`_writeIndex` ≠ 0), et le rendu ne voit plus aucune nouvelle frame :
                // c'était l'« aperçu figé » au bout d'une quinzaine de secondes.
                return _timestamps[LogicalToSlot(FindClosestLogicalIndex(targetTimestampNs))];
            }
        }

        /// <summary>Copie la frame correspondant exactement à cet horodatage.</summary>
        public bool TryCopyFrame(long timestampNs, byte[] destination)
        {
            if (destination.Length < FrameBytes) return false;

            lock (_sync)
            {
                if (_count == 0) return false;

                int low = 0;
                int high = _count - 1;
                while (low <= high)
                {
                    int mid = low + ((high - low) / 2);
                    int slot = LogicalToSlot(mid);
                    long stamp = _timestamps[slot];

                    if (stamp == timestampNs)
                    {
                        Buffer.BlockCopy(_slots[slot], 0, destination, 0, FrameBytes);
                        return true;
                    }

                    if (stamp < timestampNs) low = mid + 1;
                    else high = mid - 1;
                }

                return false;
            }
        }

        /// <summary>
        /// Index **logique** (0 = la plus ancienne frame, `_count - 1` = la plus récente)
        /// de la frame la plus proche de la cible.
        ///
        /// Attention : ce n'est PAS une case du tableau — l'appelant doit passer par
        /// <see cref="LogicalToSlot"/> (les deux notions ne coïncident que tant que le
        /// buffer n'a pas bouclé).
        /// </summary>
        private int FindClosestLogicalIndex(long targetTimestampNs)
        {
            // Les horodatages sont croissants dans l'ordre logique : recherche binaire
            // du dernier <= cible, puis comparaison avec son successeur.
            int low = 0;
            int high = _count - 1;
            int best = 0;

            while (low <= high)
            {
                int mid = low + ((high - low) / 2);
                long stamp = _timestamps[LogicalToSlot(mid)];

                if (stamp <= targetTimestampNs)
                {
                    best = mid;
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            int next = Math.Min(best + 1, _count - 1);
            long bestDiff = Math.Abs(_timestamps[LogicalToSlot(best)] - targetTimestampNs);
            long nextDiff = Math.Abs(_timestamps[LogicalToSlot(next)] - targetTimestampNs);

            return nextDiff < bestDiff ? next : best;
        }

        private int LogicalToSlot(int logicalIndex) =>
            ((_writeIndex - _count + logicalIndex) % _slots.Length + _slots.Length) % _slots.Length;

        private static byte[][] CreateSlots(int capacity, int size)
        {
            var slots = new byte[capacity][];
            for (int i = 0; i < capacity; i++)
            {
                slots[i] = new byte[size];
            }

            return slots;
        }
    }
}
