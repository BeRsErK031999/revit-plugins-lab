using System;
using System.Collections.Generic;
using System.IO;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // One engineer-supplied reference from the same LIRA result set checks the
    // AS1..AS4 permutation. It cannot validate the source calculation or its registration.
    public static class AspVerification
    {
        private const double Tolerance = 0.01; // cm²/m
        private const double Epsilon = 1e-10;

        private static double Separation(IsoFace face)
        {
            double gap = double.MaxValue;
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < i; j++)
                    gap = Math.Min(gap, Math.Abs(face.Value(i) - face.Value(j)));
            return gap;
        }

        // Suggest only the FE number. The engineer must independently obtain all four values.
        public static int SuggestId(IReadOnlyList<IsoFace> faces, double z)
        {
            if (faces == null) throw new ArgumentNullException("faces");
            double best = 2 * Tolerance + Epsilon;
            int id = 0;
            foreach (var face in faces)
            {
                if (face.Z != z || !face.AxisAligned) continue;
                double gap = Separation(face);
                if (gap > best)
                {
                    best = gap;
                    id = face.Id;
                }
            }
            return id;
        }

        public static IReadOnlyList<IsoFace> Confirm(IReadOnlyList<IsoFace> faces, int id, double z,
            double topX, double topY, double bottomX, double bottomY)
        {
            if (faces == null) throw new ArgumentNullException("faces");
            IsoFace reference = null;
            foreach (var face in faces)
            {
                if (face.Id != id) continue;
                if (reference != null)
                    throw new InvalidDataException("Номер контрольного КЭ повторяется в файле.");
                reference = face;
            }
            if (id <= 0 || reference == null || reference.Z != z)
                throw new InvalidDataException("На выбранной отметке нет контрольного КЭ " + id + ".");
            if (!reference.AxisAligned)
                throw new InvalidDataException("Местные оси контрольного КЭ повёрнуты. Выберите КЭ с осью X1 вдоль X.");
            // Even the tolerance intervals must not overlap. Four identical minimum
            // values can agree perfectly in any order and provide no orientation evidence.
            if (Separation(reference) <= 2 * Tolerance + Epsilon)
                throw new InvalidDataException("Выберите КЭ, где все четыре As различаются больше чем на 0,02 см²/м.");
            double[] entered = { topX, topY, bottomX, bottomY };
            for (int k = 0; k < entered.Length; k++)
                if (!(entered[k] >= 0 && Math.Abs(entered[k] - reference.Value(k)) <= Tolerance + Epsilon))
                    throw new InvalidDataException("Контрольное значение «" + IsoFace.Labels[k] +
                        "» не совпало с ASP. Проверьте вариант расчёта, номер КЭ, единицы и местные оси.");

            var result = new List<IsoFace>(faces.Count);
            foreach (var face in faces)
            {
                bool verified = face.Z == z && face.AxisAligned;
                result.Add(face.Verified == verified ? face : new IsoFace(face.Id, face.Z, face.X, face.Y,
                    face.TopX, face.TopY, face.BottomX, face.BottomY, verified, face.AxisAligned));
            }
            return result.AsReadOnly();
        }
    }
}
