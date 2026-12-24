using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;

namespace TrueBIM.Structures.Pdf
{
    internal static class Program
    {
        static readonly Dictionary<string,Assembly> Libraries=new Dictionary<string,Assembly>(StringComparer.OrdinalIgnoreCase);
        [STAThread]
        public static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            try
            {
                if(args.Length==1 && args[0]=="--test")return PdfUpdate.Verify();
                if(args.Length==1 && args[0]=="--check-window")
                {
                    var app=new Application();
                    var window=new PageWindow{ShowActivated=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.Manual,Top=-5000,Left=-5000};
                    window.Show();
                    window.UpdateLayout();
                    window.Close();
                    app.Shutdown();
                    return 0;
                }
                new Application().Run(new PageWindow());
                return 0;
            }
            catch(Exception e)
            {
                if(args.Length!=0) Console.Error.WriteLine(e);
                else MessageBox.Show(e.Message,"TrueBIM · КР · Обновление PDF");
                return 1;
            }
        }

        static Assembly Resolve(object sender,ResolveEventArgs args)
        {
            var name=new AssemblyName(args.Name).Name;
            lock(Libraries)
            {
                Assembly assembly;
                if(Libraries.TryGetValue(name,out assembly))return assembly;
                using(var source=typeof(Program).Assembly.GetManifestResourceStream("Libraries."+name+".dll"))
                {
                    if(source==null)return null;
                    using(var copy=new MemoryStream())
                    {
                        source.CopyTo(copy);
                        assembly=Assembly.Load(copy.ToArray());
                        Libraries.Add(name,assembly);
                        return assembly;
                    }
                }
            }
        }
    }
}
