using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace TrueBIM.Structures.Slabs.IsoFields
{
    // Reject a wrong workflow before parsing all FE records, hashing a large
    // file, or replacing any live preview. The full parser remains authoritative.
    public static class IsoInput
    {
        public static bool Busy(Exception error)
        {
            int code=error.HResult & 65535;
            return error is IOException && (code==32 || code==33);
        }

        public static string Explain(Exception error)
        {
            if(Busy(error))return "Файл занят. Закройте его в Excel или дождитесь окончания выгрузки ЛИРА и нажмите «Повторить».";
            if(error is UnauthorizedAccessException)return "Нет доступа на чтение. Выберите доступную копию выгрузки.";
            if(error is DecoderFallbackException)return "Проверьте кодировку. Для карты используйте UTF-8, для отчёта ЛИРА — исходный CSV.";
            return error.Message;
        }

        internal static void RequireHeader(Stream stream,bool report,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            long start=stream.Position;
            var bytes=new byte[4096];
            int n=0;
            while(n<bytes.Length)
            {
                int count=stream.Read(bytes,n,bytes.Length-n);
                if(count==0)break;
                n+=count;
                if(Array.IndexOf(bytes,(byte)10,0,n)>=0)break;
            }
            stream.Position=start;
            if(n==0)throw new InvalidDataException("Пустой файл.");
            int end=Array.FindIndex(bytes,0,n,b=>b==10 || b==13);
            if(end<0 && n==bytes.Length)throw new InvalidDataException("Слишком длинная строка заголовков.");
            if(end>=0)n=end;
            bool bom=n>=3 && bytes[0]==239 && bytes[1]==187 && bytes[2]==191;
            var utf=Encoding.UTF8.GetString(bytes,bom?3:0,n-(bom?3:0));
            string header=utf.IndexOf('\uFFFD')<0 ? utf : Encoding.GetEncoding(1251).GetString(bytes,0,n);
            if(header==AspTable.Header)
            {
                if(report)return;
                throw new InvalidDataException("Это полный отчёт ЛИРА без координат. Откройте карту ASP, затем нажмите «Сверить ASP» и выберите эту таблицу.");
            }
            string[] fields=header.Split(';','\t',',').Select(s=>s.Trim().Trim('"')).ToArray();
            if(fields.Any(s=>s.Equals("AS1",StringComparison.OrdinalIgnoreCase) || s.Equals("AS4",StringComparison.OrdinalIgnoreCase)))
            {
                var missing=AspTable.Header.Split(';').Where(c=>c.Length>0 && !fields.Contains(c)).ToArray();
                string fault=missing.Length==0?"Проверьте порядок и разделители полей.":
                    "Для полной сверки нет полей "+string.Join(", ",missing.Take(6))+(missing.Length>6?"…":".");
                throw new InvalidDataException("Таблица AS1…AS4 без координат. "+fault+
                    " Выберите в папке исходного отчёта ЛИРА «Арматура в элементах → в пластинах» полный CSV (например, tbl01.32_2.csv). Краткая копия не подходит.");
            }
            if(report)throw new InvalidDataException("Для сверки ASP нужен полный отчёт ЛИРА «Арматура в элементах → в пластинах». Для карты с координатами выберите «Карта CSV».");
        }
    }
}
