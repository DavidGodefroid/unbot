using System;
using System.Numerics;

namespace Game.Core.Simulation
{
    /// <summary>
    /// Empreinte FNV-1a sur 64 bits, alimentée champ par champ. Les réels entrent par leurs bits :
    /// deux états ne donnent la même empreinte que s'ils sont identiques au bit près.
    /// </summary>
    internal struct StateHash
    {
        private const ulong Offset = 14695981039346656037UL;
        private const ulong Prime = 1099511628211UL;

        private ulong _value;
        private bool _started;

        public ulong Value => _started ? _value : Offset;

        public void Add(ulong value)
        {
            unchecked
            {
                ulong hash = Value;
                for (int shift = 0; shift < 64; shift += 8)
                {
                    hash = (hash ^ ((value >> shift) & 0xFFUL)) * Prime;
                }

                _value = hash;
                _started = true;
            }
        }

        public void Add(long value) => Add(unchecked((ulong)value));

        public void Add(int value) => Add(unchecked((ulong)value));

        public void Add(uint value) => Add((ulong)value);

        public void Add(bool value) => Add(value ? 1UL : 0UL);

        public void Add(float value) => Add(unchecked((ulong)BitConverter.SingleToInt32Bits(value)));

        public void Add(double value) => Add(unchecked((ulong)BitConverter.DoubleToInt64Bits(value)));

        /// <summary>Longueur puis chaque caractère ; <c>null</c> compte comme une chaîne vide.</summary>
        public void Add(string? value)
        {
            int length = value?.Length ?? 0;
            Add(length);
            for (int i = 0; i < length; i++)
            {
                Add((uint)value![i]);
            }
        }

        public void Add(Vector3 value)
        {
            Add(value.X);
            Add(value.Y);
            Add(value.Z);
        }

        public void Add(Quaternion value)
        {
            Add(value.X);
            Add(value.Y);
            Add(value.Z);
            Add(value.W);
        }
    }
}
