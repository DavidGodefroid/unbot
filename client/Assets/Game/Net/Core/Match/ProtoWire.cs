using System;
using System.Text;

namespace Game.Net.Match
{
    /// <summary>Types de champ du format binaire Protobuf (ceux dont proto/match.proto a besoin).</summary>
    internal enum WireType
    {
        Varint = 0,
        Fixed64 = 1,
        LengthDelimited = 2,
        StartGroup = 3,
        EndGroup = 4,
        Fixed32 = 5,
    }

    /// <summary>
    /// Écriture au format binaire Protobuf, sans dépendance. Ne connaît aucun message : c'est
    /// <see cref="MatchCodec"/> qui décrit ceux de proto/match.proto. Comme le code généré en
    /// proto3, un scalaire nul n'est pas écrit.
    /// </summary>
    internal sealed class ProtoWriter
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private byte[] _buffer = new byte[64];

        public int Length { get; private set; }

        public byte[] ToArray()
        {
            var bytes = new byte[Length];
            Buffer.BlockCopy(_buffer, 0, bytes, 0, Length);
            return bytes;
        }

        /// <summary>Champ <c>optional</c> présent : écrit même à zéro (ADR 0010).</summary>
        public void Present(int field, ulong value)
        {
            Tag(field, WireType.Varint);
            Varint(value);
        }

        public void UInt(int field, ulong value)
        {
            if (value != 0)
            {
                Tag(field, WireType.Varint);
                Varint(value);
            }
        }

        /// <summary>int32 et int64 : un négatif s'écrit sur dix octets, comme en Go.</summary>
        public void Int(int field, long value) => UInt(field, unchecked((ulong)value));

        /// <summary>sint32 : codage zigzag, un petit négatif reste court.</summary>
        public void SInt(int field, int value) => UInt(field, (uint)((value << 1) ^ (value >> 31)));

        public void Bool(int field, bool value) => UInt(field, value ? 1UL : 0UL);

        /// <summary>Écrit sauf si les 64 bits sont nuls : -0 est écrit, comme en Go.</summary>
        public void Double(int field, double value)
        {
            ulong bits = unchecked((ulong)BitConverter.DoubleToInt64Bits(value));
            if (bits != 0)
            {
                Tag(field, WireType.Fixed64);
                Ensure(8);
                for (int i = 0; i < 8; i++)
                {
                    _buffer[Length++] = (byte)(bits >> (8 * i));
                }
            }
        }

        /// <summary>Écrit sauf si les 32 bits sont nuls : -0 est écrit, comme en Go.</summary>
        public void Float(int field, float value)
        {
            uint bits = unchecked((uint)BitConverter.SingleToInt32Bits(value));
            if (bits != 0)
            {
                Tag(field, WireType.Fixed32);
                Ensure(4);
                for (int i = 0; i < 4; i++)
                {
                    _buffer[Length++] = (byte)(bits >> (8 * i));
                }
            }
        }

        public void String(int field, string value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                Bytes(field, Utf8.GetBytes(value));
            }
        }

        /// <summary>Un élément d'un champ <c>repeated string</c> : toujours écrit, même vide, comme Go
        /// (une chaîne vide y est une valeur, pas une absence).</summary>
        public void StringElement(int field, string value)
        {
            byte[] bytes = Utf8.GetBytes(value ?? string.Empty);
            Tag(field, WireType.LengthDelimited);
            Varint((ulong)bytes.Length);
            Ensure(bytes.Length);
            Buffer.BlockCopy(bytes, 0, _buffer, Length, bytes.Length);
            Length += bytes.Length;
        }

        /// <summary>Entiers répétés, en forme compacte (« packed ») comme Go en proto3 ; rien si la liste est vide.</summary>
        public void PackedUInts(int field, System.Collections.Generic.IReadOnlyList<uint> values)
        {
            if (values == null || values.Count == 0)
            {
                return;
            }

            var inner = new ProtoWriter();
            foreach (uint v in values)
            {
                inner.Varint(v);
            }

            Bytes(field, inner.ToArray());
        }

        /// <summary>Champ <c>bytes</c> : non écrit s'il est vide, comme en proto3.</summary>
        public void Bytes(int field, byte[] value)
        {
            if (value != null && value.Length > 0)
            {
                Tag(field, WireType.LengthDelimited);
                Varint((ulong)value.Length);
                Ensure(value.Length);
                Buffer.BlockCopy(value, 0, _buffer, Length, value.Length);
                Length += value.Length;
            }
        }

        /// <summary>Message imbriqué, toujours écrit (même vide) : sa présence a un sens.</summary>
        public void Message<T>(int field, T value, Action<ProtoWriter, T> write)
        {
            var inner = new ProtoWriter();
            write(inner, value);
            Tag(field, WireType.LengthDelimited);
            Varint((ulong)inner.Length);
            Ensure(inner.Length);
            Buffer.BlockCopy(inner._buffer, 0, _buffer, Length, inner.Length);
            Length += inner.Length;
        }

        private void Tag(int field, WireType type) => Varint(((ulong)field << 3) | (ulong)type);

        private void Varint(ulong value)
        {
            Ensure(10);
            while (value >= 0x80)
            {
                _buffer[Length++] = (byte)(value | 0x80);
                value >>= 7;
            }

            _buffer[Length++] = (byte)value;
        }

        private void Ensure(int more)
        {
            if (Length + more > _buffer.Length)
            {
                Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, Length + more));
            }
        }
    }

    /// <summary>
    /// Lecture au format binaire Protobuf. Aucune méthode ne lève : une entrée tronquée ou
    /// incohérente rend faux, et le message entier est alors rejeté par <see cref="MatchCodec"/>.
    /// </summary>
    internal struct ProtoReader
    {
        /// <summary>Plus grand numéro de champ valide (2^29 − 1), comme <c>protowire.MaxValidNumber</c> en Go.</summary>
        public const int MaxFieldNumber = (1 << 29) - 1;

        /// <summary>Profondeur maximale de groupes imbriqués sautés.</summary>
        private const int MaxGroupDepth = 64;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        private readonly byte[] _bytes;
        private readonly int _end;
        private int _position;

        public ProtoReader(byte[] bytes, int offset, int count)
        {
            _bytes = bytes;
            _position = offset;
            _end = offset + count;
        }

        public bool AtEnd => _position >= _end;

        /// <summary>Lit l'en-tête du champ suivant. Faux si l'entrée est mal formée.</summary>
        public bool NextField(out int field, out WireType type)
        {
            field = 0;
            type = WireType.Varint;
            if (!Varint(out ulong tag) || tag >> 3 == 0 || tag >> 3 > MaxFieldNumber)
            {
                return false;
            }

            field = (int)(tag >> 3);
            type = (WireType)(tag & 7);
            return true;
        }

        public bool Varint(out ulong value)
        {
            value = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                if (_position >= _end)
                {
                    return false;
                }

                byte b = _bytes[_position++];
                value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80)
                {
                    // Le dixième octet ne porte qu'un bit utile.
                    return shift < 63 || b <= 1;
                }
            }

            return false;
        }

        public bool Fixed32(out uint value)
        {
            value = 0;
            if (_end - _position < 4)
            {
                return false;
            }

            for (int i = 0; i < 4; i++)
            {
                value |= (uint)_bytes[_position++] << (8 * i);
            }

            return true;
        }

        public bool Fixed64(out ulong value)
        {
            value = 0;
            if (_end - _position < 8)
            {
                return false;
            }

            for (int i = 0; i < 8; i++)
            {
                value |= (ulong)_bytes[_position++] << (8 * i);
            }

            return true;
        }

        /// <summary>Lit un champ délimité et rend un lecteur limité à son contenu.</summary>
        public bool Delimited(out ProtoReader inner)
        {
            inner = default;
            if (!Varint(out ulong length) || length > (ulong)(_end - _position))
            {
                return false;
            }

            inner = new ProtoReader(_bytes, _position, (int)length);
            _position += (int)length;
            return true;
        }

        /// <summary>Champ <c>bytes</c>, copié.</summary>
        public bool Bytes(out byte[] value)
        {
            value = Array.Empty<byte>();
            if (!Delimited(out ProtoReader inner))
            {
                return false;
            }

            value = new byte[inner._end - inner._position];
            Buffer.BlockCopy(_bytes, inner._position, value, 0, value.Length);
            return true;
        }

        /// <summary>Chaîne UTF-8 ; une séquence invalide est une erreur, comme en Go.</summary>
        public bool String(out string value)
        {
            value = string.Empty;
            if (!Delimited(out ProtoReader inner))
            {
                return false;
            }

            try
            {
                value = Utf8.GetString(_bytes, inner._position, inner._end - inner._position);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <summary>
        /// Passe un champ inconnu, groupes compris (comme Go, qui les saute jusqu'à leur fin de
        /// même numéro) : un champ ajouté plus tard par ADR est ignoré. Une fin de groupe sans
        /// début est une erreur.
        /// </summary>
        public bool Skip(int field, WireType type)
        {
            if (type != WireType.StartGroup)
            {
                return Skip(type);
            }

            var open = new System.Collections.Generic.Stack<int>();
            open.Push(field);
            while (open.Count > 0)
            {
                if (!NextField(out int f, out WireType t))
                {
                    return false;
                }

                if (t == WireType.EndGroup)
                {
                    if (open.Pop() != f)
                    {
                        return false;
                    }
                }
                else if (t == WireType.StartGroup)
                {
                    if (open.Count >= MaxGroupDepth)
                    {
                        return false;
                    }

                    open.Push(f);
                }
                else if (!Skip(t))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Passe la valeur d'un champ d'un type qui n'est pas un groupe.</summary>
        public bool Skip(WireType type)
        {
            switch (type)
            {
                case WireType.Varint:
                    return Varint(out _);
                case WireType.Fixed64:
                    return Advance(8);
                case WireType.LengthDelimited:
                    return Delimited(out _);
                case WireType.Fixed32:
                    return Advance(4);
                default:
                    return false; // groupes : voir Skip(int, WireType) ; types 6 et 7 : invalides
            }
        }

        private bool Advance(int count)
        {
            if (_end - _position < count)
            {
                return false;
            }

            _position += count;
            return true;
        }
    }
}
