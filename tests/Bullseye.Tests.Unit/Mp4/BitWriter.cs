namespace Bullseye.Tests.Unit.Mp4;

/// <summary>Writes bit fields and Exp-Golomb codes for synthetic parameter sets.</summary>
internal sealed class BitWriter
{
    private readonly List<bool> _bits = [];

    public void Put(long value, int count)
    {
        for (int i = count - 1; i >= 0; i--)
        {
            _bits.Add(((value >> i) & 1) == 1);
        }
    }

    public void Ue(long value)
    {
        int length = 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)(value + 1));
        Put(0, length - 1);
        Put(value + 1, length);
    }

    /// <summary>Appends the stop bit, pads to a byte boundary and returns the bytes.</summary>
    public byte[] ToRbsp()
    {
        Put(1, 1);
        while (_bits.Count % 8 != 0)
        {
            _bits.Add(false);
        }

        byte[] bytes = new byte[_bits.Count / 8];
        for (int i = 0; i < _bits.Count; i++)
        {
            if (_bits[i])
            {
                bytes[i / 8] |= (byte)(0x80 >> (i % 8));
            }
        }

        return bytes;
    }
}
