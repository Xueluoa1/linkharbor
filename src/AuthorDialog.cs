using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LinkHarbor
{
    sealed class AuthorDialog : Form
    {
        internal static readonly int[] Heights={0,2160,1440,1080,720,480};
        readonly List<AuthorWorkItem> items=new List<AuthorWorkItem>();
        readonly Dictionary<string,AuthorWorkItem> known=new Dictionary<string,AuthorWorkItem>(StringComparer.Ordinal);
        readonly HashSet<string> selected=new HashSet<string>(StringComparer.Ordinal);
        readonly TextBox search=new TextBox();
        readonly ChoiceBox filter=new ChoiceBox(),mode=new ChoiceBox(),quality=new ChoiceBox(),codec=new ChoiceBox();
        readonly DataGridView grid=new DataGridView();
        readonly Label heading=new Label(),count=new Label(),notice=new Label(),searchLabel=new Label();
        readonly Label[] formatLabels={new Label(),new Label(),new Label()};
        readonly CheckBox subfolder=new CheckBox();
        readonly SoftButton more=new SoftButton(),all=new SoftButton(),invert=new SoftButton(),clear=new SoftButton(),start=new SoftButton(),cancel=new SoftButton();
        readonly Func<int,CancellationToken,Task<AuthorCatalog>> fetchMore;
        readonly CancellationTokenSource lifetime;
        readonly float scale;
        int limit=120;
        bool loading,hasMore;

        public AuthorDialog(AuthorCatalog catalog,ChoiceBox mainMode,ChoiceBox mainCodec,int height,float dpiScale,
            Font font,Font titleFont,Func<int,CancellationToken,Task<AuthorCatalog>> fetch,CancellationToken token)
        {
            Text="拾链 · 选择作者作品";Font=font;BackColor=Theme.Surface;ForeColor=Theme.Ink;
            scale=dpiScale;fetchMore=fetch;lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
            AutoScaleMode=AutoScaleMode.None;StartPosition=FormStartPosition.CenterParent;
            ClientSize=new Size(S(940),S(620));MinimumSize=SizeFromClientSize(new Size(S(780),S(500)));
            heading.Font=titleFont;heading.Text=(String.IsNullOrWhiteSpace(catalog.AuthorName)?"作者":catalog.AuthorName)+" · "+catalog.Platform;
            heading.AutoEllipsis=true;count.TextAlign=ContentAlignment.MiddleRight;notice.ForeColor=Theme.Muted;notice.AutoEllipsis=true;
            searchLabel.Text="搜索标题";searchLabel.TextAlign=ContentAlignment.MiddleLeft;search.AccessibleName="搜索作品标题";
            filter.Items.AddRange(new object[]{"全部类型","视频","图文","Shorts"});filter.SelectedIndex=0;filter.AccessibleName="作品类型";
            mode.Items.AddRange(mainMode.Items);codec.Items.AddRange(mainCodec.Items);
            foreach(int h in Heights)quality.Items.Add(new Quality{Label=h==0?"最佳可用画质":"最高 "+h+"p",Height=h});
            mode.SelectedIndex=mainMode.SelectedIndex;codec.SelectedIndex=mainCodec.SelectedIndex;quality.SelectedIndex=Math.Max(0,Array.IndexOf(Heights,height));
            var choices=new[]{mode,quality,codec};
            var labels=new[]{"下载内容","最高画质","视频编码"};
            for(int i=0;i<labels.Length;i++){formatLabels[i].Text=labels[i];formatLabels[i].ForeColor=Theme.Muted;choices[i].AccessibleName=labels[i];}
            more.Text="加载更多";all.Text="全选当前可见";invert.Text="反选";clear.Text="清空选择";
            subfolder.Text="按作者名新建子文件夹";subfolder.Checked=true;
            start.Primary=true;cancel.Text="取消";cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;
            grid.ReadOnly=true;grid.AllowUserToAddRows=false;grid.AllowUserToDeleteRows=false;grid.AllowUserToResizeRows=false;
            grid.RowHeadersVisible=false;grid.MultiSelect=false;grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            grid.AutoGenerateColumns=false;grid.BackgroundColor=Color.White;grid.GridColor=Theme.Border;grid.BorderStyle=BorderStyle.None;
            grid.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;grid.EnableHeadersVisualStyles=false;
            grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(225,234,255);grid.DefaultCellStyle.SelectionForeColor=Theme.Ink;
            grid.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(233,239,248);grid.RowTemplate.Height=S(32);
            grid.Columns.Add(new DataGridViewCheckBoxColumn{HeaderText="勾选",Width=S(46)});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="序号",Width=S(54)});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="作品标题",AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="类型",Width=S(76)});
            grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText="时长",Width=S(88)});
            foreach(DataGridViewColumn column in grid.Columns)column.SortMode=DataGridViewColumnSortMode.NotSortable;
            Controls.AddRange(new Control[]{heading,count,notice,searchLabel,search,filter,more,grid,all,invert,clear,subfolder,mode,quality,codec,start,cancel});
            Controls.AddRange(formatLabels);
            search.TextChanged+=(s,e)=>RenderRows();filter.SelectedIndexChanged+=(s,e)=>RenderRows();
            grid.CellClick+=(s,e)=>{if(e.RowIndex>=0)Toggle(grid.Rows[e.RowIndex]);};
            grid.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Space && grid.CurrentRow!=null){Toggle(grid.CurrentRow);e.SuppressKeyPress=true;}};
            all.Click+=(s,e)=>ChangeVisible(false);invert.Click+=(s,e)=>ChangeVisible(true);
            clear.Click+=(s,e)=>{selected.Clear();RenderRows();};
            start.Click+=(s,e)=>{if(selected.Count>0 && !loading)DialogResult=DialogResult.OK;};
            more.Click+=async(s,e)=>await LoadMore();
            mode.SelectedIndexChanged+=(s,e)=>UpdateControls();
            Resize+=(s,e)=>Arrange();
            Append(catalog);Arrange();
        }
        int S(int size){return (int)Math.Round(scale*size);}
        void BoundsOf(Control c,int x,int y,int w,int h){c.SetBounds(S(x),S(y),S(w),S(h));}
        void Arrange()
        {
            int w=(int)(ClientSize.Width/scale),h=(int)(ClientSize.Height/scale),margin=22;
            BoundsOf(heading,margin,15,w-260,38);BoundsOf(count,w-230,17,208,32);
            BoundsOf(notice,margin,56,w-44,26);BoundsOf(searchLabel,margin,89,72,34);
            BoundsOf(search,98,94,w-410,32);BoundsOf(filter,w-296,86,148,36);BoundsOf(more,w-136,86,114,36);
            BoundsOf(grid,margin,134,w-44,h-322);
            BoundsOf(all,margin,h-178,130,34);BoundsOf(invert,160,h-178,82,34);BoundsOf(clear,250,h-178,105,34);
            BoundsOf(subfolder,w-220,h-177,198,34);
            int width=(w-68)/3;
            var choices=new[]{mode,quality,codec};
            for(int i=0;i<3;i++){
                int x=margin+i*(width+12);
                BoundsOf(formatLabels[i],x,h-131,width,21);BoundsOf(choices[i],x,h-108,width,38);
            }
            BoundsOf(cancel,w-300,h-54,94,38);BoundsOf(start,w-194,h-54,172,38);
        }
        internal List<AuthorWorkItem> SelectedWorks {get{return items.Where(i=>selected.Contains(i.Key)).ToList();}}
        internal int ModeIndex {get{return mode.SelectedIndex;}}
        internal int CodecIndex {get{return codec.SelectedIndex;}}
        internal int HeightLimit {get{return Heights[quality.SelectedIndex];}}
        internal bool UseSubfolder {get{return subfolder.Checked;}}
        static string KindText(string kind){return kind=="short"?"Shorts":kind=="gallery"?"图文":"视频";}
        void Append(AuthorCatalog catalog)
        {
            foreach(var item in catalog.Items)
            {
                AuthorWorkItem existing;
                if(known.TryGetValue(item.Key,out existing)){existing.FillMissingTitle(item);continue;}
                item.Index=items.Count+1;known.Add(item.Key,item);items.Add(item);selected.Add(item.Key);
            }
            hasMore=catalog.Truncated && limit<600;notice.Text=catalog.Notice??"";
            if(catalog.Truncated && limit>=600 && notice.Text.Length==0)notice.Text="本次最多显示 600 个作品。";
            RenderRows();
        }
        void RenderRows()
        {
            grid.Rows.Clear();
            foreach(var item in items){
                if((filter.SelectedIndex>0 && KindText(item.Kind)!=(string)filter.SelectedItem) ||
                    item.Title.IndexOf(search.Text.Trim(),StringComparison.CurrentCultureIgnoreCase)<0)continue;
                int row=grid.Rows.Add(selected.Contains(item.Key),item.Index,item.Title,KindText(item.Kind),MediaInfo.FormatDuration(item.Duration));
                grid.Rows[row].Tag=item;
            }
            UpdateControls();
        }
        void UpdateControls()
        {
            count.Text=String.Format("已选 {0} / 共 {1} 个作品",selected.Count,items.Count);
            start.Text=String.Format("开始下载（{0} 项）",selected.Count);start.Enabled=selected.Count>0 && !loading;
            more.Visible=hasMore;more.Enabled=hasMore && !loading;quality.Enabled=codec.Enabled=mode.SelectedIndex==0;
        }
        void Toggle(DataGridViewRow row)
        {
            var item=(AuthorWorkItem)row.Tag;
            if(!selected.Remove(item.Key))selected.Add(item.Key);
            row.Cells[0].Value=selected.Contains(item.Key);UpdateControls();
        }
        void ChangeVisible(bool inverse)
        {
            foreach(DataGridViewRow row in grid.Rows){
                var key=((AuthorWorkItem)row.Tag).Key;
                if(!inverse || !selected.Remove(key))selected.Add(key);
                row.Cells[0].Value=selected.Contains(key);
            }
            UpdateControls();
        }
        async Task LoadMore()
        {
            if(loading || !hasMore)return;
            int next=Math.Min(600,limit*2);
            loading=true;more.Text="加载中…";UpdateControls();
            try{
                var catalog=await fetchMore(next,lifetime.Token);
                if(IsDisposed || lifetime.IsCancellationRequested)return;
                if(catalog==null)throw new InvalidOperationException("主页已跳转，请重新解析。");
                limit=next;Append(catalog);
            }catch(OperationCanceledException){}
            catch(Exception ex){if(!IsDisposed)notice.Text="加载更多失败："+ex.Message;}
            finally{if(!IsDisposed){loading=false;more.Text="加载更多";UpdateControls();}}
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing && !IsDisposed && lifetime!=null){lifetime.Cancel();lifetime.Dispose();}
            base.Dispose(disposing);
        }
        internal async Task SmokeCheck()
        {
            if(selected.Count!=3 || !start.Enabled || !UseSubfolder)throw new Exception("作者作品默认选择错误");
            search.Text="查找";if(grid.Rows.Count!=1)throw new Exception("作者作品搜索失败");
            ChangeVisible(true);search.Clear();
            if(selected.Count!=2)throw new Exception("筛选后勾选状态丢失");
            filter.SelectedIndex=2;if(grid.Rows.Count!=1)throw new Exception("类型筛选失败");
            ChangeVisible(false);filter.SelectedIndex=0;await LoadMore();
            if(items.Count!=4 || selected.Count!=3)throw new Exception("加载更多未保留勾选");
            clear.PerformClick();if(start.Enabled || selected.Count!=0)throw new Exception("清空作者作品失败");
            ChangeVisible(false);mode.SelectedIndex=1;
            if(quality.Enabled || codec.Enabled)throw new Exception("音频模式错误");
            mode.SelectedIndex=0;if(!quality.Enabled || !codec.Enabled)throw new Exception("视频模式错误");
            foreach(var size in new[]{new Size(780,465),new Size(940,620),new Size(1100,760)}){
                ClientSize=new Size(S(size.Width),S(size.Height));Arrange();
                var visible=Controls.Cast<Control>().Where(c=>c.Visible).ToList();
                if(visible.Any(c=>!ClientRectangle.Contains(c.Bounds)) || visible.Any(c=>visible.Any(d=>d!=c && c.Bounds.IntersectsWith(d.Bounds))))
                    throw new Exception("作者弹窗控件越界或重叠");
            }
        }
    }
}
