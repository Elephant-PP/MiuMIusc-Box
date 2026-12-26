namespace MusicBox.Audio;

/// <summary>读取 WAV：8–32 位整数或 32 位浮点，多声道合成单声道。</summary>
public static class Wav
{
    public static bool Read(string path, out float[] data, out int rate)
    {
        data = [];
        rate = 44100;
        try { return Read(File.ReadAllBytes(path), out data, out rate); }
        catch { return false; }
    }

    public static bool Read(byte[] bytes, out float[] data, out int rate)
    {
        data = [];
        rate = 44100;
        if (bytes.Length < 44) return false;
        if (bytes[0] != 'R' || bytes[1] != 'I' || bytes[2] != 'F' || bytes[3] != 'F') return false;
        if (bytes[8] != 'W' || bytes[9] != 'A' || bytes[10] != 'V' || bytes[11] != 'E') return false;
        long end = 8L + BitConverter.ToUInt32(bytes, 4);
        if (end < 12 || end > bytes.Length) return false;

        int channels = 0, bits = 0, sampleRate = 0, format = 0;
        int offset = 12;
        while (offset + 8L <= end)
        {
            string id = "" + (char)bytes[offset] + (char)bytes[offset + 1] + (char)bytes[offset + 2] + (char)bytes[offset + 3];
            uint size = BitConverter.ToUInt32(bytes, offset + 4);
            int body = offset + 8;
            long next = body + (long)size + (size & 1);
            if (next > end) return false;
            if (id == "fmt ")
            {
                if (size < 16) return false;
                format = BitConverter.ToUInt16(bytes, body);
                channels = BitConverter.ToUInt16(bytes, body + 2);
                sampleRate = BitConverter.ToInt32(bytes, body + 4);
                int blockAlign = BitConverter.ToUInt16(bytes, body + 12);
                bits = BitConverter.ToUInt16(bytes, body + 14);
                if (channels < 1 || channels > 32 || sampleRate <= 0 ||
                    !(format == 1 && (bits == 8 || bits == 16 || bits == 24 || bits == 32) || format == 3 && bits == 32) ||
                    blockAlign != channels * (bits / 8)) return false;
            }
            else if (id == "data")
            {
                if (channels == 0 || bits == 0 || size == 0) return false;
                int bytesPerSample = bits / 8;
                int blockAlign = bytesPerSample * channels;
                if (size % blockAlign != 0) return false;
                int frames = (int)(size / blockAlign);
                var decoded = new float[frames];
                for (int i = 0; i < frames; i++)
                {
                    double sum = 0;
                    for (int c = 0; c < channels; c++)
                    {
                        int index = body + (i * channels + c) * bytesPerSample;
                        if (format == 3)
                        {
                            float value = BitConverter.ToSingle(bytes, index);
                            if (!float.IsFinite(value)) return false;
                            sum += Math.Clamp(value, -1f, 1f);
                        }
                        else if (bits == 16) sum += BitConverter.ToInt16(bytes, index) / 32768.0;
                        else if (bits == 8) sum += (bytes[index] - 128) / 128.0;
                        else if (bits == 24) sum += ((bytes[index] | (bytes[index + 1] << 8) | (bytes[index + 2] << 16)) << 8 >> 8) / 8388608.0;
                        else if (bits == 32) sum += BitConverter.ToInt32(bytes, index) / 2147483648.0;
                    }
                    decoded[i] = (float)(sum / channels);
                }
                data = decoded;
                rate = sampleRate;
                return true;
            }
            offset = (int)next;
        }
        return false;
    }
}
