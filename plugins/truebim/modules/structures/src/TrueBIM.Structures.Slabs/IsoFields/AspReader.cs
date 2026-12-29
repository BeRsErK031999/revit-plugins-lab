using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    /// <summary>
    /// Plate block in LIRA-SAPR 2024 examples 23, 24 and 27 (5.0) and VIZOR 2024 R2.3 exports (6.0).
    /// The observed layout requires a separate independent check of the four result columns.
    /// </summary>
    public static class AspReader
    {
        private const int HeaderSize = 272;
        private const int RecordSize = 156;
        private const int MaxPlateCount = (256 * 1024 * 1024 - HeaderSize) / RecordSize;
        private const string Signature5 = "ARM-SAPFIR_5 binary v.5.0 2015\0\0";
        private const string Signature6 = "ARM-SAPFIR_6 binary v.6.0 2022\0\0";

        public static IReadOnlyList<IsoFace> Read(Stream input, CancellationToken token)
        {
            return Scan(input,token,null);
        }

        internal static IReadOnlyList<IsoFace> Scan(Stream input, CancellationToken token,IsoWalls walls)
        {
            if (input == null) throw new ArgumentNullException("input");
            token.ThrowIfCancellationRequested();
            var header = new byte[HeaderSize];
            ReadBlock(input, header, token);
            string signature = Encoding.ASCII.GetString(header, 0, 32);
            int auxiliaryStride = BitConverter.ToInt32(header, 244);
            bool knownProfile = (signature == Signature5 && auxiliaryStride == 88) ||
                                (signature == Signature6 && auxiliaryStride == 120);
            if (!BitConverter.IsLittleEndian || !knownProfile ||
                BitConverter.ToInt32(header, 100) != RecordSize || BitConverter.ToInt32(header, 256) != 160)
                throw new InvalidDataException("Нужен двоичный ASP формата ARM-SAPFIR 5.0 или 6.0 с записями пластин по 156 байт.");

            int count = BitConverter.ToInt32(header, 96);
            if (count < 1 || count > MaxPlateCount)
                throw new InvalidDataException("В заголовке ASP отсутствуют пластины или превышен лимит размера.");
            if (input.CanSeek && input.Length - input.Position < (long)count * RecordSize)
                throw new InvalidDataException("Таблица пластин ASP обрывается до последнего элемента.");

            var faces = new List<IsoFace>(Math.Min(count, 16384));
            var ids = new HashSet<int>();
            var record = new byte[RecordSize];
            // The following blocks describe other objects. Never scan them for apparent plates.
            for (int i = 0; i < count; ++i)
            {
                ReadBlock(input, record, token);
                // ASP stores a zero-based FE index. The VIZOR model and standard
                // reinforcement tables display one-based numbers, including gaps.
                int index = BitConverter.ToInt32(record, 0);
                if (index < 0 || index == int.MaxValue || !ids.Add(index))
                    throw new InvalidDataException("Недопустимый или повторный индекс КЭ в ASP " + index + ".");
                int id = index + 1;

                if(walls!=null)
                {
                    walls.Add(record,id);
                    continue;
                }
                IsoFace plate = ReadPlate(record, id);
                if (plate == null) continue;
                if (faces.Count == IsoSource.Limit)
                    throw new InvalidDataException("В ASP больше 500 000 горизонтальных КЭ. Разделите выгрузку.");
                faces.Add(plate);
            }

            if (faces.Count == 0 && walls==null)
                throw new InvalidDataException("В ASP нет горизонтальных пластин. Проверьте выгрузку из ЛИРА-САПР.");
            return faces.AsReadOnly();
        }

        private static void ReadBlock(Stream input, byte[] block, CancellationToken token)
        {
            int offset = 0;
            while (offset < block.Length)
            {
                token.ThrowIfCancellationRequested();
                int read = input.Read(block, offset, block.Length - offset);
                if (read == 0) throw new InvalidDataException("Неполный заголовок или запись пластины ASP.");
                offset += read;
            }
        }

        private static IsoFace ReadPlate(byte[] data, int id)
        {
            int type = BitConverter.ToInt32(data, 152);
            if (type != 323 && type != 324)
                throw new InvalidDataException("Неизвестный тип пластины ASP у КЭ " + id + ".");
            int n = type == 323 ? 3 : 4;
            if (n == 3 && (BitConverter.ToSingle(data, 44) != 0 ||
                           BitConverter.ToSingle(data, 48) != 0 || BitConverter.ToSingle(data, 52) != 0))
                throw new InvalidDataException("Лишний узел в треугольном КЭ " + id + ".");

            // The second integer is shared by many records; it is not the FE number.
            // Four consecutive XYZ triples in metres. Only the first three are used by type 323.
            double z = Millimetres(data, 16, id);
            var x = new double[n];
            var y = new double[n];
            bool horizontal = true;
            for (int j = 0; j < n; ++j)
            {
                x[j] = Millimetres(data, 8 + j * 12, id);
                y[j] = Millimetres(data, 12 + j * 12, id);
                if (Millimetres(data, 16 + j * 12, id) != z) horizontal = false;
            }
            // Walls and ramps can have their own axes and negative result status codes.
            if (!horizontal) return null;
            if (!(Millimetres(data, 148, id) > 0))
                throw new InvalidDataException("Некорректная толщина пластины у КЭ " + id + ".");

            // Only an upward normal establishes the physical meaning of upper/lower.
            for (int j = 0; j < n; ++j)
            {
                int k = (j + 1) % n, l = (j + 2) % n;
                double cross = (x[k] - x[j]) * (y[l] - y[j]) - (y[k] - y[j]) * (x[l] - x[j]);
                if (cross <= 0)
                    throw new InvalidDataException("Проверьте контур и направление местной оси Z у КЭ " + id +
                        ". Для ASP нужен выпуклый контур с нормалью вверх.");
            }
            // Exported X1 is a unit vector. Retain rotated local results for diagnostics only.
            // Resolving component areas by a trigonometric projection would be unsafe.
            const double tolerance = 1e-5;
            double ax = BitConverter.ToSingle(data, 56), ay = BitConverter.ToSingle(data, 60);
            double az = BitConverter.ToSingle(data, 64);
            if (!(Math.Abs(az) <= tolerance && Math.Abs(ax * ax + ay * ay + az * az - 1) <= tolerance))
                throw new InvalidDataException("Недопустимый вектор местной оси X1 у КЭ " + id + ".");
            bool aligned = Math.Abs(ax - 1) <= tolerance && Math.Abs(ay) <= tolerance;

            // AS1..AS4 in cm²/m, compared with the VIZOR standard plate table.
            // Keep the independent per-project confirmation before detailing.
            double bottomX = BitConverter.ToSingle(data, 132);
            double topX = BitConverter.ToSingle(data, 136);
            double bottomY = BitConverter.ToSingle(data, 140);
            double topY = BitConverter.ToSingle(data, 144);
            return new IsoFace(id, z, x, y, topX, topY, bottomX, bottomY, false, aligned);
        }

        internal static double Millimetres(byte[] data, int offset, int id)
        {
            double mm = BitConverter.ToSingle(data, offset) * 1000.0;
            if (!(Math.Abs(mm) <= 1e10))
                throw new InvalidDataException("Некорректная геометрия ASP у КЭ " + id + ".");
            return mm;
        }
    }
}
