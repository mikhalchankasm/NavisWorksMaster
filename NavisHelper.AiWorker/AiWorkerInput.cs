using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace NavisHelper.AI
{
    internal static class AiWorkerInput
    {
        internal static async Task<string> ReadBoundedAsync(TextReader reader, int maxChars)
        {
            if (reader == null)
                throw new ArgumentNullException(nameof(reader));
            if (maxChars < 0)
                throw new ArgumentOutOfRangeException(nameof(maxChars));

            var input = new StringBuilder();
            var buffer = new char[4096];
            int count;
            while ((count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) != 0)
            {
                if (count > maxChars - input.Length)
                    throw new InvalidDataException("Worker input exceeds the character limit.");
                input.Append(buffer, 0, count);
            }
            return input.ToString();
        }
    }
}
