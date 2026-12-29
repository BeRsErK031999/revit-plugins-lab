using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TrueBIM.App.Modules.RevisionClouds;

internal static class Checks
{
    private static int n;
    private static void Check(bool ok,string issue)
    {
        if (!ok) throw new Exception(issue);
        ++n;
    }

    private static Sheet Sample(string label,params string[] revisions)
    {
        var s = new Sheet(label);
        for (int i=0; i<4; ++i)
        {
            s.Counts[i] = new Field(10,Names.CountName(i+1),"");
            s.Statuses[i] = new Field(10,"Лист "+(i+1),"");
        }
        foreach (var rev in revisions) s.Changes.Add(new Change(rev,"-"));
        return s;
    }

    private static void Render(Preview window, string output, bool close=true)
    {
        var panel = (FrameworkElement)window.Content;
        int w = 1024, h = new[]{"groups.png","marks.png","basic.png"}.Contains(Path.GetFileName(output)) ? 800 : 656;
        panel.Measure(new Size(w,h));
        panel.Arrange(new Rect(0,0,w,h));
        panel.UpdateLayout();
        panel.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(delegate {}));
        panel.UpdateLayout();
        var guide = window.Part<Button>("Guide");
        Check(guide.Content.ToString()=="?" && guide.IsEnabled && guide.ActualWidth>=32 &&
            guide.TranslatePoint(new Point(),panel).X>w-65,"guide available on each tab");
        int scale = 2;
        var bitmap = new RenderTargetBitmap(w*scale,h*scale,96*scale,96*scale,PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var ctx = drawing.RenderOpen()) ctx.DrawRectangle(window.Background,null,new Rect(0,0,w,h));
        bitmap.Render(drawing);
        bitmap.Render(panel);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(output)) png.Save(stream);
        if(close) window.Close();
    }

    private static Sheet HistorySample(int id, string label, string name, string old, bool pick, params string[] statuses)
    {
        var s = new Sheet(label,name,pick);
        s.History = new Field(id,"• Осн. Надп. • История",old);
        for (int i=0; i<statuses.Length; i++)
        {
            s.Changes.Add(new Change((i+1).ToString()+"\u200B",""));
            int slot = i - Math.Max(0,statuses.Length-4);
            if (slot>=0)
            {
                s.Statuses[slot]=new Field(id,"Лист "+slot,statuses[i]);
                s.Counts[slot]=new Field(id,"Количество "+slot,"");
            }
        }
        return s;
    }

    private static Button FolderButton(DependencyObject root, object folder, string tag)
    {
        var b = root as Button;
        if (b != null && b.DataContext==folder && Object.Equals(b.Tag,tag)) return b;
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var hit = FolderButton(VisualTreeHelper.GetChild(root,i),folder,tag);
            if (hit != null) return hit;
        }
        return null;
    }

    private static void FolderChecks(string dir)
    {
        var a = HistorySample(1,"5","План нижнего уровня","Изм. 1",true,"Изм.","Зам.");
        var b = HistorySample(2,"6","План верхнего уровня","",false,"Изм.");
        var c = HistorySample(3,"7","План кровли","",false);
        var d = HistorySample(4,"3","Общая схема","Изм. 2 (Зам.), 3",true,"Зам.","Изм.","Изм.");
        for(int i=0; i<3; i++) d.Changes[i] = new Change((i+2).ToString(),"");
        var e = HistorySample(5,"2","План этажа","",false,"Зам.");
        a.Folders = b.Folders = c.Folders = new[]{"Группа А","Планы"};
        d.Folders = new[]{"Группа А","Схемы"};
        e.Folders = new[]{"Группа Б","Планы"};
        var data = new[]{d,c,b,e,a};
        var win = new Preview(data,d);
        win.Part<RadioButton>("HistoryTab").IsChecked = true;
        var grid = win.Part<DataGrid>("SheetGrid");
        var group = win.Part<CheckBox>("GroupSheets");
        var expand = win.Part<Button>("ExpandFolders");
        Check(group.IsChecked==true && grid.Items.Count==10 && !grid.CanUserSortColumns,"grouped default");
        var top = (SheetFolder)grid.Items[0];
        var nested = (SheetFolder)grid.Items[1];
        Check(top.Mark==null && top.CountText=="2 из 4" && nested.Members.Count==3,"nested counts and distinct paths");
        Render(win,Path.Combine(dir,"groups.png"),false);
        var mark = FolderButton(grid,nested,"Mark");
        Check(mark!=null,"checkbox rendered");
        mark.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(top.Mark==true && win.PrepareWrite() && win.ConfirmedEdits.Count==3,"partial to complete via folder checkbox");
        FolderButton(grid,top,"Expand").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(grid.Items.Count==4 && win.PrepareWrite() && win.ConfirmedEdits.Count==3,"collapse keeps descendants");
        var search = win.Part<TextBox>("Search");
        search.Text = "верхнего";
        Check(grid.Items.Count==3 && ((SheetFolder)grid.Items[0]).Members.Count==1,"search opens matching branch");
        Render(win,Path.Combine(dir,"group-search.png"),false);
        FolderButton(grid,grid.Items[0],"Mark").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(win.PrepareWrite() && win.ConfirmedEdits.Count==2,"folder search respects hidden checks");
        search.Text = "схемы";
        Check(grid.Items.Count==3 && ((HistoryRow)grid.Items[2]).Number=="3","folder name search");
        search.Text = "";
        Check(grid.Items.Count==4,"restore collapsed folders");
        expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(grid.Items.Count==2,"collapse all");
        expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(grid.Items.Count==10,"expand all");
        group.IsChecked=false;
        group.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(grid.Items.Count==5 && grid.CanUserSortColumns && win.PrepareWrite() && win.ConfirmedEdits.Count==2,"flat preserves marks");
        win.Close();
    }
    private static void NewChecks(string folder)
    {
        var a=HistorySample(1,"1","Общие данные","",false,"");
        var b=HistorySample(2,"2","План этажа","",false,"Зам.","Изм.");
        var c=HistorySample(3,"3","Общая схема","",false,"Изм.");
        a.Folders=b.Folders=new[]{"Группа А"};
        c.Folders=new[]{"Группа Б"};
        var clouds=b.Changes[0].Clouds;
        clouds.Add(new Field(1,"Марка","1"));
        clouds.Add(new Field(2,"Марка","3"));
        clouds.Add(new Field(3,"Марка","7"));
        clouds.Add(new Field(4,"Марка","","",false));
        c.Changes[0].Clouds.Add(new Field(7,"Марка",""));
        var sheets=new[]{a,b,c};
        var plan=new Plan(sheets,null,null,true,true,true,true);
        Check(plan.Rows[0].Count=="→ -" && plan.Rows[0].Status=="→ Зам.","empty values start with arrow");
        Check(plan.Rows[1].Marks=="1, 2, 3, 7" && plan.Rows[1].Writes.Single(e=>e.Field.Name=="Марка").Value=="2","gap filled no changes to 7");
        Check(plan.Rows.Last().Marks=="1","numbering restarts");
        var special=Sample("13","10","10\u200b");
        foreach (var f in new[]{new Field(80,"Марка","01"),new Field(81,"Марка","А-2"),new Field(82,"Марка","01")})
            special.Changes[0].Clouds.Add(f);
        special.Changes[1].Clouds.Add(new Field(83,"Марка",""));
        var preservePlan=new Plan(new[]{special},null,null,true,false,false,true);
        Check(preservePlan.Edits.Count==1 && preservePlan.Edits.Single().Value=="2","text, duplicate, leading zero, hidden suffix");
        var compact=new Plan(new[]{special},null,null,true,false,false,false);
        Check(compact.Rows[0].Marks=="1–3" && compact.Rows[1].Marks=="4","compact available");
        var revision=new RevisionChoice(1001,6,"Условное изменение",false);
        var r1=new RemovalRow(101,"2","План этажа","4",false,false);
        var r2=new RemovalRow(102,"3","Общая схема","4",true,false);
        var r3=new RemovalRow(103,"4","Узлы","4",true,false);
        var outside=new RemovalRow(-1,"Вне листа","Отдельный вид · ID 1003","4",false,false);
        r1.Clouds[70]=true; r1.Clouds[71]=true; r1.Clouds[72]=true;
        r2.Clouds[60]=true; r2.Clouds[61]=true; r2.Clouds[62]=false;
        outside.Clouds[75]=false;
        revision.Rows.AddRange(new[]{r1,r2,r3,outside});
        var other=new RevisionChoice(1002,7,"Замена",false);
        var separate=new RemovalRow(101,"2","План этажа","4\u200b",true,true);
        separate.Clouds[99]=true;
        other.Rows.Add(separate);
        var win=new Preview(sheets,b,new[]{revision,other});
        var grid=win.Part<DataGrid>("CloudGrid");
        Check(win.Part<CheckBox>("Preserve").IsChecked==true && ((FrameworkElement)win.Content).FindName("Numbering")==null,"per-sheet only and preserve default");
        Check(win.ResultPlan.Rows.Count==2 && win.ResultPlan.Rows.All(r=>r.Sheet=="2"),"current sheet only");
        var top=(SheetFolder)grid.Items[0];
        Check(top.Mark==null && top.Members.Count==2,"first tab folder partial selection");
        Render(win,Path.Combine(folder,"basic.png"),false);
        FolderButton(grid,top,"Mark").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(win.ResultPlan.Rows.Count==3 && win.ResultPlan.Rows.All(r=>r.Sheet!="3"),"clouds select folder");
        win.Part<TextBox>("CloudSearch").Text="Общие данные";
        Check(grid.Items.Count==3 && win.ResultPlan.Rows.Count==3,"cloud search retains hidden selections");
        win.Part<Button>("CloudClear").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!win.PrepareWrite(),"no cloud writes on empty");
        win.Part<Button>("CloudFound").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(win.PrepareWrite() && win.ConfirmedEdits.All(e=>e.Field.Id==1),"found selection scopes writes");
        win.Part<Button>("Current").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(win.ResultPlan.Rows.Count==2,"current reset");
        win.Part<ComboBox>("Revision").SelectedIndex=1;
        Check(win.ResultPlan.Rows.Count==1 && win.ResultPlan.Rows[0].Sheet=="2","revision within selected sheets");

        win.Part<RadioButton>("RemovalTab").IsChecked=true;
        var choices=win.Part<ComboBox>("RemovalRevision");
        Check(!win.PrepareWrite() && choices.Items.Count==3,"no implicit deletion");
        choices.SelectedIndex=1;
        var del=win.Part<CheckBox>("DeleteClouds");
        var manual=win.Part<CheckBox>("RemoveChecks");
        del.IsChecked=true;del.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!win.PrepareWrite(),"must choose rows");
        r1.Selected=r2.Selected=true;
        Check(win.PrepareWrite() && win.ConfirmedRemoval.Clouds.Count==6 && win.ConfirmedRemoval.Uncheck.Count==0,"clouds alone");
        var deletion=win.ConfirmedRemoval;
        var allRevisions=new[]{revision,other};
        var withSketch=deletion.Clouds.Concat(new long[]{2108,2109,2110,2111,2112,2113,2114,2115}).ToArray();
        Check(deletion.MatchesDeletedClouds(withSketch,allRevisions),"normal Revit deletion includes sketch lines and automatic dimensions");
        Check(!deletion.MatchesDeletedClouds(withSketch.Skip(1),allRevisions),"missing selected cloud rolls back");
        Check(!deletion.MatchesDeletedClouds(withSketch.Concat(new long[]{99}),allRevisions),"protect another revision with same displayed number");
        Check(!deletion.MatchesDeletedClouds(withSketch.Concat(new long[]{75}),allRevisions),"protect unselected cloud outside schedules");
        manual.IsChecked=true;manual.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(win.PrepareWrite() && win.ConfirmedRemoval.Uncheck.SetEquals(new long[]{102}) && win.ConfirmedEdits.Count==0,"both actions isolated");
        Render(win,Path.Combine(folder,"removal.png"),false);
        del.IsChecked=false;del.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(win.PrepareWrite() && win.ConfirmedRemoval.Clouds.Count==0 && win.ConfirmedRemoval.Uncheck.Count==1,"additional only");
        choices.SelectedIndex=2;
        Check(!win.PrepareWrite() && del.IsChecked==false && manual.IsChecked==false,"change resets operations");
        del.IsChecked=true;del.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(win.PrepareWrite() && win.ConfirmedRemoval.Clouds.SetEquals(new long[]{99}) && win.ConfirmedRemoval.Choice.Id==1002,"exact revision identity");
        win.Part<RadioButton>("CloudTab").IsChecked=true;
        Check(win.PrepareWrite() && win.ConfirmedRemoval==null && win.ConfirmedEdits.Count>0,"switch back cannot remove");
        win.Close();
        r3.Clouds[62]=false;
        Check(!new RemovalPlan(revision,true,true).CanApply,"shared outside scope blocked");
        r3.Selected=true;
        Check(new RemovalPlan(revision,true,true).Clouds.Count==6,"shared dedup");
        outside.Selected=true;
        Check(new RemovalPlan(revision,true,true).Clouds.Count==7,"unscheduled explicit");
        var issued=new RevisionChoice(100,10,"",true);
        issued.Rows.Add(r2);
        Check(!new RemovalPlan(issued,true,true).CanApply,"issued protected");
    }
    private static void OverflowChecks(string folder)
    {
        var a=HistorySample(101,"2","План этажа","",true,"Зам.","Изм.","Зам.","Изм.","Изм.");
        a.Folders=new[]{"Группа А"};
        var choice=new RevisionChoice(1001,1,"Условное изменение",false);
        var duplicate=new RevisionChoice(1002,2,"Второе изменение",false);
        var wrong=new RemovalRow(101,"2","План этажа","1",true,true);
        duplicate.Rows.Add(wrong);
        var other=new RemovalRow(102,"3","Общая схема","1",true,true);
        choice.Rows.Add(other);
        var first=new RemovalRow(101,"2","План этажа","1",false,false);
        choice.Rows.Add(first);
        a.Changes[0].RemovalTarget=first;
        a.Changes[1].RemovalTarget=wrong;
        for (int i=1;i<=3;i++)
        {
            a.Changes[0].Clouds.Add(new Field(100+i,"Марка",i.ToString()));
            first.Clouds.Add(100+i,true);
        }
        a.Changes[1].Clouds.Add(new Field(110,"Марка","1","",false));
        a.Changes[2].Clouds.Add(new Field(111,"Марка","1"));
        a.Changes[2].Clouds.Add(new Field(112,"Марка","2","",false));
        a.Changes[3].Clouds.Add(new Field(113,"Марка","1"));
        a.Counts[0]=new Field(101,"Количество","1");
        a.Counts[1]=new Field(101,"Количество","2");
        a.Counts[2]=new Field(101,"Количество","1");
        var normal=HistorySample(102,"3","Общая схема","",true,"Зам.");
        normal.Folders=a.Folders;
        normal.Changes[0].Clouds.Add(new Field(120,"Марка","1"));
        normal.Changes[0].Clouds.Add(new Field(121,"Марка","2"));
        normal.Counts[0]=new Field(102,"Количество","1");
        other.Clouds.Add(120,true);
        other.Clouds.Add(121,true);
        var win=new Preview(new[]{a,normal},a,new[]{duplicate,choice});
        var grid=win.Part<DataGrid>("CloudGrid");
        Render(win,Path.Combine(folder,"marks.png"),false);
        Check(win.Part<TextBlock>("Summary").Text.Contains("4 изменениями — 1") &&
            win.PrepareWrite() && win.ConfirmedEdits.Count==2 &&
            win.ConfirmedEdits.All(e=>e.Field.Id==102),"mixed selection writes only normal stamp");
        var row=win.ResultPlan.Rows[0];
        Check(row.CanNavigate && win.ResultPlan.Rows.Skip(1).All(r=>!r.CanNavigate),"only overflow can navigate");
        var selection=new CloudSelection(new[]{a,normal},a);
        selection.Calculate(win.ResultPlan);
        selection.Filter("",true,true);
        Check(selection.All.First().Visible.Single()==row,"overflow action available in differences");
        selection.SelectOnly(normal);
        Check(selection.SelectedPlan().Rows.All(r=>!r.SkippedStamp),"no warning for unselected sheet");
        var button=FolderButton(grid,row,"GoToRemoval");
        Check(button!=null && button.Visibility==Visibility.Visible && button.ActualWidth>80,"overflow action rendered");
        var combo=win.Part<ComboBox>("RemovalRevision");
        var del=win.Part<CheckBox>("DeleteClouds");
        var clear=win.Part<CheckBox>("RemoveChecks");
        combo.SelectedItem=duplicate;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(win.Part<RadioButton>("RemovalTab").IsChecked==true && combo.SelectedItem==choice &&
            first.Selected && !other.Selected && win.ConfirmedRemoval==null && win.DialogResult!=true,"jump by identity, no deletion");
        Render(win,Path.Combine(folder,"shortcut.png"),false);
        Check(del.IsChecked==true && clear.IsChecked==false && win.PrepareWrite() &&
            win.ConfirmedRemoval.Clouds.SetEquals(new long[]{101,102,103}) && !win.ConfirmedRemoval.Uncheck.Any(),"only selected sheet clouds");
        win.Close();
        foreach (bool mixed in new[]{false,true})
        {
            other.Clouds.Clear();
            if(mixed) other.Clouds.Add(555,false);
            var b=HistorySample(102,"3","Общая схема","",false,"Зам.","Изм.","Изм.","Изм.","Изм.");
            b.Changes[0].RemovalTarget=other;
            var next=new Preview(new[]{b},b,new[]{choice});
            next.Part<ComboBox>("RemovalRevision").SelectedItem=choice;
            next.Part<CheckBox>("DeleteClouds").IsChecked=true;
            Render(next,Path.Combine(folder,"jump-test.png"),false);
            FolderButton(next.Part<DataGrid>("CloudGrid"),next.ResultPlan.Rows[0],"GoToRemoval")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(next.PrepareWrite() && next.ConfirmedRemoval.Uncheck.SetEquals(new long[]{102}) &&
                next.ConfirmedRemoval.Clouds.SetEquals(mixed ? new long[]{555}:new long[0]) &&
                other.Selected && !first.Selected,"same choice resets previous sheet and options");
            next.Close();
        }
    }

    private static void SignatureChecks()
    {
        Check(SignatureRows.Slot("СтрокаИ01.Подпись")==1 && SignatureRows.Slot("СтрокаИ04. Подпись")==4 &&
            SignatureRows.Slot("Строка01.Подпись")==0 && SignatureRows.Slot("СтрокаИ01")==0,"only revision signatures");
        Check(SignatureRows.IsBlankType("• (Подпись) • Нет подписи") &&
            !SignatureRows.IsBlankType("• (Подпись) Проверил"),"empty family type");
        var ids=new long[]{101,102,103,104};
        var move=SignatureRows.Moves(ids,new long[]{101,103,104},102,4);
        Check(move.Count==3 && move[2]==3 && move[3]==4 && move[4]==0,"move consecutive signatures");
        Check(SignatureRows.Moves(ids,ids,102,4).Count==0,"manual check or cloud remains");
        var five=new long[]{100,101,102,103,104};
        move=SignatureRows.Moves(five,ids,100,4);
        Check(move.Count==4 && move[1]==2 && move[2]==3 && move[3]==4 && move[4]==0,"first of five shifts physical signature slots");
        var values=new long[]{7,8,8,7};
        var shifted=values.ToArray();
        foreach(var item in move) shifted[item.Key-1]=item.Value==0 ? 0 : values[item.Value-1];
        Check(shifted.SequenceEqual(new long[]{8,8,7,0}),"preserve equal adjacent signatures and blank the last one");
        Check(SignatureRows.Moves(five,five.Take(4).ToArray(),104,4).Count==0,"fifth revision has no signature slot");
        Check(SignatureRows.Moves(five,five,100,4).Count==0,"first of five retained by sheet checkbox");
        move=SignatureRows.Moves(five,new long[]{100,101,103,104},102,4);
        Check(move.Count==2 && move[3]==4 && move[4]==0,"third of five clears last slot");
        move=SignatureRows.Moves(new long[]{101,102},new long[]{102},101,4);
        Check(move.Count==2 && move[1]==2 && move[2]==0,"leave unused rows alone");
        move=SignatureRows.Moves(ids,new long[]{101,102,103},104,2);
        Check(move.Count==0,"fourth revision outside two-line title block");
        move=SignatureRows.Moves(ids,new long[]{102,103,104},101,2);
        Check(move.Count==2 && move[1]==2 && move[2]==0,"two-line title block");
        Check(SignatureRows.Moves(new long[]{101},new long[0],101,4)[1]==0,"last signature cleared");
        for (int count=1;count<=8;count++)
        for (int limit=1;limit<=4;limit++)
        for (int index=0;index<count;index++)
        {
            long[] before=Enumerable.Range(1,count).Select(n=>(long)n).ToArray();
            long[] after=before.Where(id=>id!=before[index]).ToArray();
            long[] original=before.Take(limit).ToArray();
            var actual=original.ToArray();
            foreach(var pair in SignatureRows.Moves(before,after,before[index],limit))
                actual[pair.Key-1]=pair.Value==0 ? 0 : original[pair.Value-1];
            var expected=original.Where(id=>id!=before[index])
                .Concat(Enumerable.Repeat(0L,limit)).Take(original.Length);
            Check(actual.SequenceEqual(expected),"signature identity for all positions and capacities");
        }
        bool rejected=false;
        try { SignatureRows.Moves(ids,new long[]{101,104},102,4); }
        catch (InvalidOperationException) { rejected=true; }
        Check(rejected,"unexpected changes cannot reassign signatures");
    }
    private static void SheetParameterChecks()
    {
        // Filtering a non-consecutive revision must not change its position in the stamp.
        var gaps=Sample("7","2","3","4","11");
        for(int i=1;i<=4;i++) gaps.Changes[2].Clouds.Add(new Field(90+i,"Марка",i.ToString()));
        var selected=new Plan(new[]{gaps},gaps,"4",false,true,true,false);
        Check(selected.Rows.Single().Slot=="Изм03" && selected.Edits.Count==2,"third revision stays in third slot");
        Check(selected.Edits.Single(e=>e.Field==gaps.Counts[2]).Value=="4" &&
              selected.Edits.Single(e=>e.Field==gaps.Statuses[2]).Value=="Изм.","write only the third pair");
        gaps.History=new Field(10,"История","");
        string[] labels={"Зам.","Нов.","Изм.","Аннул."};
        for(int i=0;i<4;i++) gaps.Statuses[i]=new Field(10,"Лист "+(i+1),labels[i]);
        Check(new HistoryRow(gaps,true).Next=="Изм. 2 (Зам.), 3 (Нов.), 4, 11 (Аннул.)","history maps gaps from bottom to top");
        gaps.Statuses[2]=new Field(10,"Лист 3","Зам.");
        var over=Sample("8","1","2","3","4","5");
        over.Changes[0].Clouds.Add(new Field(300,"Марка",""));
        over.Changes[3].Clouds.Add(new Field(301,"Марка",""));
        for(int i=0;i<4;i++)
        {
            over.Counts[i]=new Field(8,"Количество","","нет параметра");
            over.Statuses[i]=new Field(8,"Лист","","только чтение");
        }
        foreach(bool counts in new[]{true,false})
        foreach(bool status in new[]{true,false})
        {
            var mixed=new Plan(new[]{over,gaps},null,"4",true,counts,status,true);
            var skipped=mixed.Rows.Single(r=>r.Sheet=="8");
            Check(!mixed.Blocked && mixed.Edits.Count==1+(counts?1:0)+(status?1:0) &&
                mixed.Edits.Single(e=>e.Field.Id==301).Value=="1" &&
                mixed.Edits.All(e=>e.Field.Id!=8),"filtered batch writes marks and four-entry stamp only");
            Check(skipped.Count==(counts?"Пропуск":"—") && skipped.Status==(status?"Пропуск":"—") &&
                skipped.SkippedStamp==(counts || status),"independent options for overflow");
        }
        var overOnly=new Preview(new[]{over},over);
        Check(overOnly.PrepareWrite() && overOnly.ConfirmedEdits.Select(e=>e.Field.Id).SequenceEqual(new long[]{300,301}),
            "only marks on overflow, including oldest record");
        var markOption=overOnly.Part<CheckBox>("Marks");
        markOption.IsChecked=false;
        markOption.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!overOnly.PrepareWrite() && !overOnly.ResultPlan.Blocked && overOnly.ResultPlan.Edits.Count==0,
            "no empty transaction for skipped stamps");
        overOnly.Close();
        // Physical field positions for history, 0 means no status field.
        var cases = new[] {
            new[]{1}, new[]{1,2}, new[]{1,2,3}, new[]{1,2,3,4},
            new[]{0,1,2,3,4}, new[]{0,0,1,2,3,4}
        };
        foreach (var slots in cases)
        {
            var sheet=Sample("1",Enumerable.Range(1,slots.Length).Select(i=>i.ToString()).ToArray());
            sheet.History=new Field(10,"История","");
            for(int i=0;i<slots.Length;i++)
                if(i%2==0) sheet.Changes[i].Clouds.Add(new Field(100+i,"Марка",""));
            for(int i=0;i<slots.Length;i++)
            {
                var plan=new Plan(new[]{sheet},sheet,(i+1).ToString(),false,true,true,false);
                int number=slots[i];
                if(slots.Length>4)
                {
                    var r=plan.Rows.Single();
                    Check(r.Slot==(number==0?"Вне 4 строк":"—") && r.SkippedStamp &&
                        r.Count=="Пропуск" && r.Status=="Пропуск" && !plan.Blocked && plan.Edits.Count==0,
                        "filter never enables stamp writes for overflow");
                    continue;
                }
                Check(plan.Rows.Single().Slot=="Изм0"+number && plan.Edits.Count==2,"preview matches physical slot");
                Check(plan.Edits.Single(e=>e.Field==sheet.Counts[number-1]).Value==(i%2==0?"1":"-"),"count field");
                Check(plan.Edits.Single(e=>e.Field==sheet.Statuses[number-1]).Value==(i%2==0?"Изм.":"Зам."),"status field");
            }
            for(int i=0;i<4;i++) sheet.Statuses[i]=new Field(10,"Лист "+(i+1),"Статус "+(i+1));
            string expected="Изм. "+String.Join(", ",slots.Select((n,i)=>(i+1).ToString()+(n==0?"":" (Статус "+n+")")));
            Check(new HistoryRow(sheet,true).Next==expected,"history reads the displayed status fields in revision order");
        }
    }
    private static void AccumulationChecks()
    {
        var first = HistorySample(1,"1","Тест","",true,"Зам.","Изм.","Аннул.","Изм.");
        var four = new HistoryRow(first,true);
        Check(four.Next=="Изм. 1 (Зам.), 2, 3 (Аннул.), 4","initial four");
        var fifth = HistorySample(1,"1","Тест",four.Next,true,"","Изм.","Аннул.","Изм.","Зам.");
        var five = new HistoryRow(fifth,true);
        Check(five.Next=="Изм. 1 (Зам.), 2, 3 (Аннул.), 4, 5 (Зам.)","fifth keeps first");
        var sixth = HistorySample(1,"1","Тест",five.Next,true,"","","Изм.","Нов.","Зам.","Аннул.");
        var six = new HistoryRow(sixth,true);
        Check(six.Next=="Изм. 1 (Зам.), 2, 3, 4 (Нов.), 5 (Зам.), 6 (Аннул.)","sixth replaces active statuses");
        sixth.History = new Field(1,"История",six.Next);
        Check(new HistoryRow(sixth,true).Edit==null,"no duplicates on repeat");
        var late = HistorySample(2,"2","Тест"," ",true,"","","Изм.","Нов.","Зам.","Аннул.");
        Check(new HistoryRow(late,true).Next=="Изм. 1, 2, 3, 4 (Нов.), 5 (Зам.), 6 (Аннул.)","empty late start");
        var archived = HistorySample(3,"3","Тест","Изм. №1 (Нов.); 2; 7 (А, Б (архив)); 10 (Зам.)",true,"Зам.","Изм.");
        archived.Changes[0]=new Change("2\u200b","");
        archived.Changes[1]=new Change("10\u200c","");
        var merged = new HistoryRow(archived,true);
        Check(merged.Next=="Изм. 1 (Нов.), 2 (Зам.), 7 (А, Б (архив)), 10","Dynamo and history-only numbers");
        archived.History = new Field(3,"История",merged.Next);
        Check(new HistoryRow(archived,true).Edit==null,"repeat with archived numbers");
        var same = HistorySample(4,"4","Тест","Изм. 1 (Нов.), 1 (Зам.), 2, 3",true,"","Аннул.","Изм.","Изм.","Зам.");
        same.Changes[1] = new Change("1\u200d","");
        for (int i=2;i<5;i++) same.Changes[i] = new Change(i.ToString(),"");
        var duplicate = new HistoryRow(same,true);
        Check(duplicate.Next=="Изм. 1 (Нов.), 1 (Аннул.), 2, 3, 4 (Зам.)","same number distinct slots");
        same.History = new Field(4,"История",duplicate.Next);
        Check(new HistoryRow(same,true).Edit==null,"stable same number entries");
        foreach (var raw in new[]{"Текст вручную","Изм. 1 (Зам.), 2 (Аннул.","Изм. 1, ???","Изм. 1, 2)"})
        {
            archived.History = new Field(3,"История",raw);
            var row = new HistoryRow(archived,true);
            Check(row.Invalid && row.Edit==null && row.Existing==raw,"bad old text preserved");
        }
        fifth.Changes[1].Clouds.Add(new Field(650,"Марка",""));
        var window = new Preview(new[]{fifth},fifth);
        Check(window.PrepareWrite() && window.ConfirmedEdits.Single().Field.Id==650,"first tab never writes history");
        window.Part<RadioButton>("HistoryTab").IsChecked=true;
        Check(window.PrepareWrite() && window.ConfirmedEdits.Single().Value==five.Next,"history tab only");
        window.Part<RadioButton>("CloudTab").IsChecked=true;
        Check(window.PrepareWrite() && window.ConfirmedEdits.Single().Field.Id==650,"switch back isolates history");
        window.Close();
    }

    private static void HistoryChecks(string folder)
    {
        var s = HistorySample(1,"01","Общие данные","Изм. 1, 2",true,"Изм.","Изм.","Зам.","Аннул.");
        var t = HistorySample(12,"12","Общая схема","Изм. №4 (Зам.)",true,"Зам.","Изм.","Изм.");
        for(int i=0;i<3;i++) t.Changes[i] = new Change((i+2).ToString(),"-");
        var u = HistorySample(13,"13","Фрагменты","",false);
        var v = HistorySample(4,"04","План первого этажа","Изм. 1",false,"Изм.");
        var w = HistorySample(8,"08","Узлы","",false,"Нов."," Изм. ");
        var data = new[]{t,u,v,s,w};
        var h = new HistorySelection(data);
        Check(h.Rows.Count==5 && h.Edits().Count==2 && h.Rows[0].Number=="01","browser selection");
        Check(h.Edits()[0].Value=="Изм. 1, 2, 3 (Зам.), 4 (Аннул.)","history format");
        Check(h.Edits()[1].Value=="Изм. 2 (Зам.), 3, 4","sheet 12 history");
        Check(h.Rows[2].Next=="Изм. 1 (Нов.), 2","arbitrary status");
        Check(h.Edits().All(e=>e.Field==s.History || e.Field==t.History),"only history writes");
        h.Search("пЛаН");
        h.SelectFound();
        Check(h.Rows.Count(r=>r.Selected)==3 && h.Edits().Count==2,"hidden rows retained");
        h.SelectChanges();
        Check(h.Rows.Count(r=>r.Selected)==1 && h.Edits().Count==0,"unchanged omitted");
        h.Search("1"); h.SelectChanges();
        Check(h.Edits().Count==2 && !h.Rows.Last().Selected,"only with changes");
        h.Clear();
        Check(h.Edits().Count==0,"clear");
        Check(new HistorySelection(new[]{u,v,w}).Rows.All(r=>r.Selected),"default all");
        var test = HistorySample(9,"9","Тест","Предыдущая история",false);
        Check(new HistoryRow(test,true).Edit==null,"no clearing empty sheet");
        test = HistorySample(9,"9","Тест","",false,"-","Зам.","Изм.","Аннул.","Нов.");
        Check(new HistoryRow(test,true).Next=="Изм. 1, 2 (Зам.), 3, 4 (Аннул.), 5 (Нов.)","more than four");
        test.Changes[4] = new Change("10\u200C3","");
        Check(new HistoryRow(test,true).Next.EndsWith("10 (Нов.)"),"two digits and hidden suffix");
        test.Statuses[3] = new Field(9,"Лист","","параметр не найден");
        Check(new HistoryRow(test,true).Invalid,"missing status");
        test.Statuses[3] = new Field(9,"Лист","Аннул.","только чтение");
        Check(new HistoryRow(test,true).Next.EndsWith("10 (Аннул.)"),"readonly source");
        test.History = new Field(9,"История","","только чтение");
        Check(new HistoryRow(test,true).Invalid,"readonly target");
        var window = new Preview(data,t);
        window.Part<RadioButton>("HistoryTab").IsChecked = true;
        var grid = window.Part<DataGrid>("SheetGrid");
        Check(grid.Items.Count==5 && window.Part<Button>("Apply").IsEnabled,"history active");
        window.Part<TextBox>("Search").Text = "12";
        Check(grid.Items.Count==1 && window.Part<TextBlock>("Summary").Text.Contains("Скрыто поиском 1"),"live search");
        window.Part<TextBox>("Search").Text = "";
        window.Part<RadioButton>("CloudTab").IsChecked = true;
        Check(window.Part<DockPanel>("CloudPanel").Visibility==Visibility.Visible,"cloud tab");
        window.Part<RadioButton>("HistoryTab").IsChecked = true;
        Check(window.Part<DockPanel>("HistoryPanel").Visibility==Visibility.Visible,"history tab");
        var items = grid.Items.Cast<HistoryRow>().ToArray();
        items[0].Selected = false;
        Check(window.PrepareWrite() && window.ConfirmedEdits.Count == 1 &&
            window.ConfirmedEdits.Single().Field == t.History && window.TransactionName == "История изменений","actual write selection");
        window.Part<Button>("Clear").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!window.PrepareWrite() && !window.Part<Button>("Apply").IsEnabled, "empty selection disabled");
        window.Part<TextBox>("Search").Text = "1";
        window.Part<Button>("WithChanges").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Part<TextBox>("Search").Text = "";
        Check(window.PrepareWrite() && window.ConfirmedEdits.Count == 2,"mass select and restore");
        Render(window,Path.Combine(folder,"history.png"));
    }

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            string pdf = Guide.Extract(args[0]);
            byte[] expected = File.ReadAllBytes(args[1]);
            Check(System.Text.Encoding.ASCII.GetString(expected,0,5)=="%PDF-" &&
                File.ReadAllBytes(pdf).SequenceEqual(expected),"guide extracted intact");
            using (File.Open(pdf,FileMode.Open,FileAccess.Read,FileShare.Read))
                Check(Guide.Extract(args[0])==pdf,"reuse guide while the reader has it open");
            File.WriteAllText(pdf,"partial");
            Check(File.ReadAllBytes(Guide.Extract(args[0])).SequenceEqual(expected),"repair damaged guide");
            Check(Names.Number("010\u200b12")=="10" && Names.Number("12.7")=="12","initial number");
            Check(Names.Number("№4")=="" && Names.Number("0")=="0","no arbitrary digits");
            Check(Names.Key(Names.CountName(2))==Names.Key("•Осн. Надп. • Изм02. Кол.уч.изм"),"spaces/dot");
            var s = Sample("12","2","3","4");
            for(int i=0;i<3;i++)
            {
                s.Counts[i] = new Field(2100,Names.CountName(i+1),new[]{"-","4","3"}[i]);
                s.Statuses[i] = new Field(2100,"Лист "+(i+1),"Зам.");
            }
            int j=0;
            foreach(var id in new[]{2101,2102,2103,2104})
                s.Changes[1].Clouds.Add(new Field(id,"Марка",(++j).ToString()));
            s.Changes[2].Clouds.Add(new Field(2105,"Марка","1"));
            s.Changes[2].Clouds.Add(new Field(2106,"Марка","3"));
            s.Changes[2].Clouds.Add(new Field(2107,"Марка","2","",false));
            var win = new Preview(new[]{s},s);
            var p = win.ResultPlan;
            Check(!p.Blocked && p.Edits.Count==2 && p.Edits.All(e=>e.Value=="Изм." && e.Field.Id==2100),"sheet 12");
            Check(p.Rows[2].Direct==2 && p.Rows[2].Views==1 && p.Rows[2].Marks=="1–3","view + sheet");
            Check(p.Rows[0].Count=="-" && p.Rows[0].Status=="Зам." && p.CloudIds.Count==7,"additional revision");
            Render(win,Path.Combine(args[0],"preview.png"));
            for(int i=1;i<3;++i) s.Statuses[i] = new Field(2100,"Лист "+(i+1),"Изм.");
            Check(new Plan(new[]{s},s,null,true,true,true,false).Edits.Count==0,"repeat");
            var t = Sample("2","1","8","10","10\u200b","11");
            t.Changes[2].Clouds.Add(new Field(25,"Марка","2"));
            t.Changes[3].Clouds.Add(new Field(27,"Марка","2"));
            t.Changes[4].Clouds.Add(new Field(29,"Марка","7"));
            p = new Plan(new[]{t},t,"10",true,true,true,false);
            Check(p.Rows.Count==2 && p.Rows.All(r=>r.SkippedStamp && r.Slot=="—"),"distinct Revit entries count before filter");
            Check(p.Rows[0].Marks=="2" && p.Rows[1].Marks=="1" && p.Edits.Count==1 && p.Edits[0].Field.Id==27,"suffix numbering");
            p = new Plan(new[]{t},t,null,true,true,true,false);
            Check(p.Rows[0].Slot=="Вне 4 строк" && p.Rows[4].Marks=="1","last four");
            Check(p.Rows[1].Status=="Пропуск" && p.Rows[1].Count=="Пропуск","manual revision skipped");
            var u = Sample("10","10");
            u.Changes[0].Clouds.Add(new Field(39,"Марка",""));
            p = new Plan(new[]{u,t},null,"10",true,false,false,true);
            Check(p.Rows.Last().Marks=="1" && p.Edits.Count==1,"preserve existing and restart per sheet");
            p = new Plan(new[]{u,t},null,"10",true,false,false,false);
            Check(p.Rows.Last().Marks=="1","restart on sheet");
            u.Changes[0].Clouds.Add(t.Changes[3].Clouds[0]);
            Check(new Plan(new[]{u,t},null,null,true,false,false,false).Blocked,"shared conflicts");
            p = new Plan(new[]{u,t},null,"10",true,false,false,true);
            Check(!p.Blocked && p.CloudIds.Count==3 && p.Edits.Count==1,"shared untouched");
            u.Counts[0]=new Field(80,"Кол.",null,"нет параметра");
            Check(new Plan(new[]{u},u,null,false,true,false,false).Blocked,"missing field");
            Check(!new Plan(new[]{u},u,null,false,false,true,false).Blocked,"independent controls");
            NewChecks(args[0]);
            SignatureChecks();
            OverflowChecks(args[0]);
            FolderChecks(args[0]);
            SheetParameterChecks();
            AccumulationChecks();
            HistoryChecks(args[0]);
            Console.WriteLine(n+" checks passed");
            return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
