using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace Workstation {
 internal partial class Workspace {
    static readonly Brush previewMint=ColorOf("#7CE0C5"),previewBlue=ColorOf("#92C9FF"),
        previewGold=ColorOf("#F1C486"),previewGray=ColorOf("#8FA8C0"),previewLilac=ColorOf("#C8ACFF");
    static readonly FontFamily mono=new FontFamily("Consolas, Microsoft JhengHei UI");
    static readonly Regex keywords=new Regex(
        @"(?<comment>//.*|/\*.*?\*/)|(?<str>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*')|"+
        @"(?<num>\b(?:0x[0-9a-fA-F]+|\d+(?:\.\d+)?)\b)|(?<word>\b(?:if|else|elif|end|for|while|do|then|done|fi|case|esac|foreach|in|not|and|or|is|of|let|var|const|static|using|from|import|as|export|def|fn|function|return|class|interface|extends|self|this|new|void|int|double|bool|char|float|string|public|private|internal|protected|async|await|try|except|catch|throw|break|continue|switch|default|true|false|null|True|False|None|struct|typedef|enum|include|package|endmodule|module|assign|wire|logic|reg|input|output|inout|always|posedge|negedge|always_ff|always_comb|parameter|localparam|begin|entity|architecture|signal|process|library|downto|set|proc|puts)\b)|"+
        @"(?<call>\b[a-zA-Z_]\w*(?=\s*\())|(?<status>\b(?:WARN(?:ING)?|ERROR|FATAL|FAIL(?:ED)?|PASS|INFO|OK)\b)",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(35));
    internal sealed class CodeRow {
        internal long Number;
        internal int ActiveMatch=-1;
        internal string Value,Search;
        internal bool Hash,RevealMatch,Error;
        internal LogColors Colors;
    }
    public sealed class CodeLine:TextBlock {
        public CodeLine(){
            FontFamily=mono;FontSize=14;Padding=new Thickness(5,1,14,1);
            DataContextChanged+=delegate{Paint(DataContext as CodeRow);};
        }
        void Paint(CodeRow row){
            Inlines.Clear();Background=row!=null&&row.Error?ColorOf("#4D252C"):Brushes.Transparent;if(row==null)return;
            Inlines.Add(new Run(row.Number.ToString().PadLeft(6)+"   "){Foreground=previewGray});
            string s=row.Value;
            if(!String.IsNullOrEmpty(row.Search)){
                int p=0,at,hits=0;
                while((at=s.IndexOf(row.Search,p,StringComparison.OrdinalIgnoreCase))>=0){
                    if(++hits>120){
                        if(row.ActiveMatch<p)break;
                        at=row.ActiveMatch;
                    }
                    if(at>p)Inlines.Add(new Run(s.Substring(p,at-p)));
                    var match=new Run(s.Substring(at,row.Search.Length)){Background=at==row.ActiveMatch?previewMint:previewGold,Foreground=Brushes.Black};
                    Inlines.Add(match);
                    if(at==row.ActiveMatch&&row.RevealMatch){
                        row.RevealMatch=false;
                        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(delegate{
                            if(match.Parent==this&&DataContext==row&&IsVisible)match.BringIntoView();
                        }));
                    }
                    p=at+row.Search.Length;
                }
                Inlines.Add(new Run(s.Substring(p)));return;
            }
            if(row.Colors!=null){
                if(!row.Colors.Paint(this,s))Inlines.Add(new Run(s));
                return;
            }
            if(s.Length>4096){Inlines.Add(new Run(s));return;}
            int start=0,tokens=0;
            try{
                foreach(Match m in keywords.Matches(s)){
                    if(++tokens>180)break;
                    int hash=row.Hash?s.IndexOf('#',start,m.Index-start):-1;
                    if(hash>=0)break;
                    if(m.Index>start)Inlines.Add(new Run(s.Substring(start,m.Index-start)));
                    Brush color=m.Groups["comment"].Success?previewGray:m.Groups["str"].Success?previewMint:
                        m.Groups["num"].Success?previewGold:m.Groups["call"].Success?previewBlue:
                        m.Groups["status"].Success?(m.Value=="PASS"||m.Value=="OK"?previewMint:ColorOf("#FF9686")):previewLilac;
                    Inlines.Add(new Run(m.Value){Foreground=color});
                    start=m.Index+m.Length;
                }
            }catch(RegexMatchTimeoutException){ }
            int comment=row.Hash?s.IndexOf('#',start):-1;
            if(comment>=0){
                if(comment>start)Inlines.Add(new Run(s.Substring(start,comment-start)));
                Inlines.Add(new Run(s.Substring(comment)){Foreground=previewGray});
            }else if(start<s.Length)Inlines.Add(new Run(s.Substring(start)));
        }
    }
    static ListBox CodeList(){
        var list=new ListBox{Background=ColorOf("#0F151F"),Foreground=ColorOf("#D8E5F4"),FontFamily=mono,
            BorderBrush=ColorOf("#293849"),Padding=new Thickness(0,6,0,6),
            ItemTemplate=new DataTemplate{VisualTree=new FrameworkElementFactory(typeof(CodeLine))}};
        list.ItemContainerStyle=PreviewItemStyle();
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Auto);
        VirtualizingStackPanel.SetIsVirtualizing(list,true);
        VirtualizingStackPanel.SetVirtualizationMode(list,VirtualizationMode.Recycling);
        return list;
    }
    static Style PreviewItemStyle(){
        var style=new Style(typeof(ListBoxItem));
        var frame=new FrameworkElementFactory(typeof(Border));
        frame.SetBinding(Border.BackgroundProperty,new Binding("Background"){RelativeSource=RelativeSource.TemplatedParent});
        frame.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        style.Setters.Add(new Setter(Control.TemplateProperty,new ControlTemplate(typeof(ListBoxItem)){VisualTree=frame}));
        var selected=new Trigger{Property=ListBoxItem.IsSelectedProperty,Value=true};
        selected.Setters.Add(new Setter(Control.BackgroundProperty,ColorOf("#23424E")));
        var hover=new Trigger{Property=UIElement.IsMouseOverProperty,Value=true};
        hover.Setters.Add(new Setter(Control.BackgroundProperty,ColorOf("#1A2A3D")));
        style.Triggers.Add(hover);style.Triggers.Add(selected);
        return style;
    }
    static DataGrid CsvGrid(TableSample table){
        var grid=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,
            CanUserDeleteRows=false,CanUserSortColumns=false,CanUserReorderColumns=false,
            HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.None,
            EnableColumnVirtualization=true,EnableRowVirtualization=true,Background=ColorOf("#101721"),
            RowBackground=ColorOf("#151F2D"),AlternatingRowBackground=ColorOf("#192638"),
            BorderBrush=ColorOf("#33465A"),Foreground=ColorOf("#DBEAF5"),MinRowHeight=31,
            ColumnHeaderHeight=33,FontSize=14,ClipboardCopyMode=DataGridClipboardCopyMode.None};
        var style=new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        style.Setters.Add(new Setter(Control.ForegroundProperty,previewMint));
        style.Setters.Add(new Setter(Control.BackgroundProperty,ColorOf("#223247")));
        style.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(10,0,10,0)));grid.ColumnHeaderStyle=style;
        var cell=new Style(typeof(TextBlock));
        cell.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(9,4,9,4)));
        cell.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty,114.0));
        cell.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
        cell.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding("Text"){RelativeSource=RelativeSource.Self}));
        for(int col=0;col<table.Columns;col++){
            int n=col+1;string label="";
            while(n>0){n--;label=(char)('A'+n%26)+label;n/=26;}
            grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new Binding("["+col+"]"){Mode=BindingMode.OneWay},
                MinWidth=90,MaxWidth=340,Width=DataGridLength.SizeToCells,ElementStyle=cell});
        }
        grid.ItemsSource=table.Rows.Select(row=>{
            var fields=new string[table.Columns];Array.Copy(row,fields,row.Length);return fields;
        }).ToList();
        return grid;
    }
    static readonly Regex spans=new Regex(@"(\x60[^\x60\n]+\x60|\*\*[^*\n]+\*\*|\*[^*\n]+\*|!?\[[^\]\n]{1,512}\]\([^\)\n]{1,1024}\))",
        RegexOptions.None,TimeSpan.FromMilliseconds(40));
    static void MarkdownRuns(Paragraph p,string line,ref int budget){
        int start=0;
        if(line.Length<8192&&budget>0)try{
            foreach(Match m in spans.Matches(line)){
                if(--budget<0)break;
                if(m.Index>start)p.Inlines.Add(new Run(line.Substring(start,m.Index-start)));
                string v=m.Value;
                if(v[0]==96)p.Inlines.Add(new Run(v.Substring(1,v.Length-2)){FontFamily=mono,Foreground=previewMint,Background=ColorOf("#233549")});
                else if(v.StartsWith("**"))p.Inlines.Add(new Bold(new Run(v.Substring(2,v.Length-4))));
                else if(v[0]=='*')p.Inlines.Add(new Italic(new Run(v.Substring(1,v.Length-2))));
                else p.Inlines.Add(new Run(v.Substring(v.IndexOf('[')+1,v.IndexOf(']')-v.IndexOf('[')-1)){Foreground=previewBlue,ToolTip=v});
                start=m.Index+m.Length;
            }
        }catch(RegexMatchTimeoutException){ }
        if(start<line.Length)p.Inlines.Add(new Run(line.Substring(start)));
    }
    // Build only inert WPF objects. Do not load URLs, external images or markup.
    static FlowDocumentScrollViewer MarkdownView(string text,out bool limited){
        var doc=new FlowDocument{PagePadding=new Thickness(28,16,28,24),FontSize=15,
            FontFamily=new FontFamily("Segoe UI, Microsoft JhengHei UI"),Foreground=ColorOf("#DCE8F5")};
        bool code=false;int count=0,budget=5000;limited=false;
        foreach(var raw in text.Split('\n')){
            if(++count>1800){limited=true;break;}
            string line=raw.TrimEnd();
            if(line.StartsWith("\x60\x60\x60")||line.StartsWith("~~~")){code=!code;continue;}
            var p=new Paragraph{Margin=new Thickness(0,0,0,5)};
            var title=Regex.Match(line,@"^(#{1,6})\s+(.+)$");
            if(code){
                p.FontFamily=mono;p.FontSize=14;p.Foreground=previewMint;p.Background=ColorOf("#1C2A3C");
                p.Margin=new Thickness(0);p.Padding=new Thickness(12,3,10,3);p.Inlines.Add(new Run(raw));
            }else if(line=="---"||line=="***"){
                p.BorderThickness=new Thickness(0,1,0,0);p.BorderBrush=ColorOf("#3B526A");p.FontSize=4;
            }else if(line==""){p.FontSize=6;}
            else {
                if(title.Success){
                    int level=title.Groups[1].Length;
                    p.FontSize=level==1?26:level==2?21:17;p.FontWeight=FontWeights.SemiBold;
                    p.Foreground=level==1?Brushes.White:previewMint;p.Margin=new Thickness(0,10,0,7);
                    line=title.Groups[2].Value;
                }else if(line.StartsWith("> ")){
                    p.BorderBrush=previewMint;p.BorderThickness=new Thickness(3,0,0,0);
                    p.Padding=new Thickness(12,2,4,2);p.Foreground=previewBlue;line=line.Substring(2);
                }else if(Regex.IsMatch(line,@"^\s*[-*+] ")){
                    p.Margin=new Thickness(16,0,0,5);line=Regex.Replace(line,@"^\s*[-*+] ","•  ");
                }else if(line.StartsWith("|")){p.FontFamily=mono;p.Foreground=previewBlue;}
                MarkdownRuns(p,line,ref budget);
            }
            doc.Blocks.Add(p);
        }
        return new FlowDocumentScrollViewer{Document=doc,IsToolBarVisible=false,Background=ColorOf("#101721"),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
    }
 }
}
