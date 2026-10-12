namespace Bullseye.Media.Mp4;

/// <summary>Reads the bit fields of an RBSP (emulation prevention already removed), including Exp-Golomb codes.</summary>
internal sealed class BitReader(byte[] data)
{
    private int _position;

    public int ReadBits(int count)
    {
        int value = 0;
        for (int i = 0; i < count; i++)
        {
            value = (value << 1) | ReadBit();
        }

        return value;
    }

    public int ReadBit()
    {
        if (_position >> 3 >= data.Length)
        {
            throw new InvalidDataException("The parameter set ends before all its fields were read.");
        }

        int bit = (data[_position >> 3] >> (7 - (_position & 7))) & 1;
        _position++;
        return bit;
    }

    public void Skip(int count)
    {
        for (int i = 0; i < count; i++)
        {
            ReadBit();
        }
    }

    /// <summary>Unsigned Exp-Golomb, ue(v).</summary>
    public int ReadUe()
    {
        int zeros = 0;
        while (ReadBit() == 0)
        {
            if (++zeros > 30)
            {
                throw new InvalidDataException("Invalid Exp-Golomb code in a parameter set.");
            }
        }

        return (1 << zeros) - 1 + (zeros > 0 ? ReadBits(zeros) : 0);
    }

    /// <summary>Signed Exp-Golomb, se(v).</summary>
    public int ReadSe()
    {
        int code = ReadUe();
        return (code & 1) == 1 ? (code + 1) >> 1 : -(code >> 1);
    }
}
