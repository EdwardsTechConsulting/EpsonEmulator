using System.Collections.Generic;
using System.IO;

namespace EpsonEmulator.Core
{
    internal sealed class RealTimeStatusFilter
    {
        private int _state;

        public void Process(byte[] bytes, int count, Stream printData, List<byte> responses)
        {
            for (var index = 0; index < count; index++)
            {
                var value = bytes[index];
                if (_state == 0)
                {
                    if (value == 0x10) _state = 1;
                    else printData.WriteByte(value);
                }
                else if (_state == 1)
                {
                    if (value == 0x04) _state = 2;
                    else
                    {
                        printData.WriteByte(0x10);
                        if (value != 0x10) { printData.WriteByte(value); _state = 0; }
                    }
                }
                else if (value >= 1 && value <= 4)
                {
                    responses.Add(0x12);
                    _state = 0;
                }
                else
                {
                    printData.WriteByte(0x10);
                    printData.WriteByte(0x04);
                    if (value == 0x10) _state = 1;
                    else { printData.WriteByte(value); _state = 0; }
                }
            }
        }

        public void Flush(Stream printData)
        {
            if (_state >= 1) printData.WriteByte(0x10);
            if (_state >= 2) printData.WriteByte(0x04);
            _state = 0;
        }
    }
}
