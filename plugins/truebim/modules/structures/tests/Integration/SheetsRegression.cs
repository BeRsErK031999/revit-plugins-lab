using System;
using System.Collections.Generic;
using System.Linq;
using TrueBIM.Structures.Revit.Sheets;
using TrueBIM.Structures.Slabs.Tests;

internal static class SheetsRegression
{
    private static void Reject(params string[] stems)
    {
        try { SheetRules.ValidateOutputNames(stems); }
        catch (ArgumentException) { return; }
        throw new Exception("Unsafe path or duplicate accepted.");
    }

    private static void Check(bool ok,string message)
    {
        if(!ok) throw new Exception(message);
    }

    private static void Main()
    {
        SheetsTests.Run();
        Reject("КЖ №1","кж №1");
        foreach(var stem in new[]{null,"","  "," A","B ",".","..","A.","A\0B","A:B","A?B",
            "A/B","A\\B","C:\\file","../relative","\\\\server\\folder","PRN","COM1.tmp","LPT²","con .dwg"})
            Reject(stem);
        string prefix=new string('x',93);
        var rows=SheetRules.UniqueOutputNames(new[]{prefix,prefix,prefix,"КЖ 01","КЖ 02"});
        SheetRules.ValidateOutputNames(rows);
        Check(rows[2].Length>93,"suffix after truncation");
        var stems=new[]{"A:B","A?B","A/B","A\\B","A*B"};
        var safe=SheetRules.UniqueOutputNames(stems.Select(n=>SheetRules.FileStem("01",n,".pdf")));
        SheetRules.ValidateOutputNames(safe);
        Check(safe[4]=="01 A_B (5)","collision after conversion");
        var a=new SheetRules.Box(-200,-150,300,450);
        var existing=new List<SheetRules.Box>{new SheetRules.Box(-180,200,100,480)};
        var right=a.Place(195,600,existing,5);
        Check(right!=null && right.Left==105 && right.Top==450 && right.Bottom==-150,"offset sheet coordinates");
        Check(!a.Permits(new SheetRules.Box(104,-150,300,450),existing,5),"clearance");
        Console.WriteLine("PASS SheetsRegression: sheet rules, export paths, collisions and margins");
    }
}
