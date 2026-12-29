using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    public static class AspTests
    {
        private const int Start = 272;
        private const int Size = 156;

        private static void Put(byte[] data, int offset, int value)
        { BitConverter.GetBytes(value).CopyTo(data, offset); }

        private static void Put(byte[] data, int offset, float value)
        { BitConverter.GetBytes(value).CopyTo(data, offset); }

        private static void Node(byte[] data, int offset, int index, float x, float y, float z)
        {
            Put(data, offset + 8 + 12 * index, x);
            Put(data, offset + 12 + 12 * index, y);
            Put(data, offset + 16 + 12 * index, z);
        }

        // Synthetic profile with repeated group numbers, two levels and a wall.
        // No installed LIRA software or proprietary sample files are required.
        private static byte[] Fixture()
        {
            var data = new byte[Start + Size * 4 + 8];
            Encoding.ASCII.GetBytes("ARM-SAPFIR_5 binary v.5.0 2015").CopyTo(data, 0);
            Put(data, 96, 4);
            Put(data, 100, Size);
            Put(data, 244, 88);
            Put(data, 256, 160);
            for (int i = 0; i < 4; ++i)
            {
                int offset = Start + Size * i;
                Put(data, offset, i + 100);
                Put(data, offset + 4, 33);
                float z = i < 2 ? 16 : 0;
                Node(data, offset, 0, 0, -1, z);
                Node(data, offset, 1, 1, -1, z);
                Node(data, offset, 2, 1, i == 3 ? -1 : 0, i == 3 ? 3 : z);
                if (i != 0) Node(data, offset, 3, 0, i == 3 ? -1 : 0, i == 3 ? 3 : z);
                Put(data, offset + 56, 1.0f);
                Put(data, offset + 132, i == 3 ? -21.0f : 1.0f);
                Put(data, offset + 136, i == 0 ? 2.0f : 1.0f);
                Put(data, offset + 140, 3.0f);
                Put(data, offset + 144, 4.0f);
                Put(data, offset + 148, 0.2f);
                Put(data, offset + 152, i == 0 ? 323 : 324);
            }
            return data;
        }

        private static IReadOnlyList<IsoFace> Read(byte[] data)
        {
            using (var stream = new MemoryStream(data))
                return AspReader.Read(stream, CancellationToken.None);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new Exception("Invalid ASP input or ambiguous verification was accepted.");
        }

        private static void Corrupt(Action<byte[]> mutation)
        {
            var data = Fixture();
            mutation(data);
            Reject(() => Read(data));
        }

        public static void Run()
        {
            var data = Fixture();
            var faces = Read(data);
            if (faces.Count != 3 || faces[0].Id != 101 || faces[0].Z != 16000 ||
                faces[0].X.Length != 3 || faces[0].X[1] != 1000 || faces[0].Y[0] != -1000 ||
                faces[2].X.Length != 4 || faces[2].Z != 0 || faces[2].X[3] != 0 ||
                faces[0].TopX != 2 || faces[0].TopY != 4 || faces[0].BottomX != 1 ||
                faces[0].BottomY != 3 || faces[0].Verified || faces[1].Verified || faces[2].Verified)
                throw new Exception("ASP geometry, unit conversion, layers or verification flag incorrect.");

            Reject(() => Read(new byte[50]));
            Reject(() => Read(new byte[Start + Size]));
            Array.Resize(ref data, Start + Size * 4 - 1);
            Reject(() => Read(data));
            Corrupt(b => b[0] = 0);
            Corrupt(b => Put(b, 96, int.MaxValue));
            Corrupt(b => Put(b, 100, Size + 4));
            Corrupt(b => Put(b, Start + 152, 325));
            Corrupt(b => Put(b, Start + Size, 100));
            Corrupt(b => Put(b, Start, -1));
            Corrupt(b => Put(b, Start, int.MaxValue));
            var first = Fixture();
            Put(first, Start, 0);
            if (Read(first)[0].Id != 1)
                throw new Exception("ASP zero-based index must map to the first FE number in VIZOR.");
            Corrupt(b => Put(b, Start + 44, 1f));
            Corrupt(b => Put(b, Start + 16, float.NaN));
            Corrupt(b => Put(b, Start + 132, -21f));
            Corrupt(b => Put(b, Start + 136, float.PositiveInfinity));
            Corrupt(b => Put(b, Start + 148, 0f));
            Corrupt(b => Node(b, Start, 2, 1, -2, 16)); // reversed normal
            Corrupt(b => Node(b, Start, 2, 1, -1, 16)); // repeated vertex
            Corrupt(b => Put(b, Start + 56, 0f));
            Corrupt(b => Put(b, Start + 64, 0.1f));
            Corrupt(b => Put(b, Start + 56, float.NaN));
            Corrupt(b => { Put(b, 96, 1); Node(b, Start, 2, 1, 0, 20); }); // only slope

            if (AspVerification.SuggestId(faces, 16000) != 101 || AspVerification.SuggestId(faces, 0) != 0)
                throw new Exception("Ambiguous ASP reference suggested.");
            var confirmed = AspVerification.Confirm(faces, 101, 16000, 2.01, 3.99, 1, 3);
            if (!confirmed[0].Verified || !confirmed[1].Verified || confirmed[2].Verified ||
                faces[0].Verified || confirmed[0].TopX != 2)
                throw new Exception("ASP confirmation must preserve input and qualify only the chosen level.");
            Reject(() => AspVerification.Confirm(faces, 101, 0, 2, 4, 1, 3));
            Reject(() => AspVerification.Confirm(faces, 101, 16000, 4, 2, 1, 3));
            Reject(() => AspVerification.Confirm(faces, 101, 16000, 2.011, 4, 1, 3));
            Reject(() => AspVerification.Confirm(faces, 101, 16000, double.NaN, 4, 1, 3));
            Reject(() => AspVerification.Confirm(faces, 102, 16000, 1, 4, 1, 3));
            Reject(() => AspVerification.Confirm(faces, 999, 16000, 2, 4, 1, 3));
            var close = Fixture();
            Put(close, Start + 136, 1.015f);
            Reject(() => AspVerification.Confirm(Read(close), 101, 16000, 1.015, 4, 1, 3));
            var version6 = Fixture();
            Encoding.ASCII.GetBytes("ARM-SAPFIR_6 binary v.6.0 2022").CopyTo(version6, 0);
            Reject(() => Read(version6)); // version and auxiliary record stride must agree
            Put(version6, 244, 120);
            Put(version6, Start + 60, 0.000002f);
            Put(version6, Start + Size + 56, 0f);
            Put(version6, Start + Size + 60, 1f);
            Put(version6, Start + Size + 136, 8f);
            var mixed = Read(version6);
            if (!mixed[0].AxisAligned || mixed[1].AxisAligned || mixed[1].TopX != 8 ||
                AspVerification.SuggestId(mixed, 16000) != 101)
                throw new Exception("Rotated local results used as global components.");
            Reject(() => AspVerification.Confirm(mixed, 102, 16000, 8, 4, 1, 3));
            var partial = AspVerification.Confirm(mixed, 101, 16000, 2, 4, 1, 3);
            if (!partial[0].Verified || partial[1].Verified || partial[1].AxisAligned || partial[2].Verified)
                throw new Exception("Confirmation accepted a rotated ASP element.");
            try
            {
                using (var stream = new MemoryStream(Fixture()))
                    AspReader.Read(stream, new CancellationToken(true));
                throw new Exception("ASP cancellation ignored.");
            }
            catch (OperationCanceledException) { }
        }
    }
}
