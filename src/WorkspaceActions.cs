using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LinkHarbor
{
    sealed partial class MainForm
    {
        const string LinkHint="支持作品链接、作者主页与分享文案，多条用换行或分号分隔";
        static int CountLinks(string text)
        {
            try{return Arguments.SplitLinks(text).Count(Arguments.IsVideoLink);}
            catch(ArgumentException){return 0;}
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys keys)
        {
            return HandleShortcut(keys) || base.ProcessCmdKey(ref msg,keys);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(HandleShortcut(e.KeyData)){e.Handled=true;e.SuppressKeyPress=true;}
            else base.OnKeyDown(e);
        }
        bool HandleShortcut(Keys keys)
        {
            if(keys==(Keys.Control|Keys.Enter))
            {
                if(!busy && parse.Enabled && !String.IsNullOrWhiteSpace(url.Text))parse.PerformClick();
                return true;
            }
            if(keys==(Keys.Control|Keys.Shift|Keys.Enter))
            {
                if(!busy && download.Enabled)download.PerformClick();
                return true;
            }
            return false;
        }
        void AppendInput(string text)
        {
            if(busy || String.IsNullOrWhiteSpace(text))return;
            string separator=url.TextLength>0 && !url.Text.EndsWith("\n") && !url.Text.EndsWith("\r")?Environment.NewLine:"";
            if((long)url.TextLength+separator.Length+text.Length>url.MaxLength)
            {SetStatus("文本过长","请分批添加链接。");return;}
            url.AppendText(separator+text);url.Focus();url.SelectionStart=url.TextLength;url.ScrollToCaret();
        }
        void PasteLinks()
        {
            try{AppendInput(Clipboard.GetText());}
            catch(ExternalException){SetStatus("剪贴板暂时不可用","请稍后重新粘贴。");}
        }
        bool CopyText(string text)
        {
            if(String.IsNullOrEmpty(text))return false;
            try{Clipboard.SetText(text);return true;}
            catch(ExternalException){SetStatus("剪贴板暂时不可用","请稍后重新复制。");return false;}
        }
        static string DroppedText(IDataObject data)
        {
            foreach(string format in new[]{DataFormats.UnicodeText,DataFormats.Text,"UniformResourceLocatorW","UniformResourceLocator"})
            {
                object value=data.GetData(format,false);
                if(value is string)return ((string)value).TrimEnd('\0');
                var stream=value as MemoryStream;
                if(stream!=null)return (format=="UniformResourceLocatorW"?Encoding.Unicode:Encoding.UTF8).GetString(stream.ToArray()).TrimEnd('\0');
            }
            return "";
        }
        void LinkDrag(object sender,DragEventArgs e)
        {
            e.Effect=DragDropEffects.None;
            if(busy || e.Data==null || (e.AllowedEffect & DragDropEffects.Copy)==0)return;
            bool supported=e.Data.GetDataPresent(DataFormats.FileDrop,false) ? DroppedCookieFiles(e)!=null :
                new[]{DataFormats.UnicodeText,DataFormats.Text,"UniformResourceLocatorW","UniformResourceLocator"}.Any(f=>e.Data.GetDataPresent(f,false));
            if(supported)e.Effect=DragDropEffects.Copy;
        }
        void LinkDrop(object sender,DragEventArgs e)
        {
            LinkDrag(sender,e);
            if(e.Effect!=DragDropEffects.Copy)return;
            if(!e.Data.GetDataPresent(DataFormats.FileDrop,false)){AppendInput(DroppedText(e.Data));return;}
            foreach(string path in DroppedCookieFiles(e)??new string[0])
            {
                try
                {
                    if(SiteCookieFile.IsCookieDocument(path))AddCookieFiles(new[]{path});
                    else if(new FileInfo(path).Length>4L*url.MaxLength)SetStatus("文本过长","请分批添加链接。");
                    else AppendInput(File.ReadAllText(path,new UTF8Encoding(false,true)));
                }
                catch(IOException){SetStatus("未能读取文本文件",Path.GetFileName(path));}
                catch(UnauthorizedAccessException){SetStatus("无法访问文本文件",Path.GetFileName(path));}
                catch(DecoderFallbackException){SetStatus("文本编码无效","请使用 UTF-8 编码保存文本文件。");}
            }
        }
        void PickCookieFiles(Form owner)
        {
            using(var picker=new OpenFileDialog{Title="添加 Netscape 格式 Cookie 文件（可多选）",Filter="Cookie 文本文件|*.txt|所有文件|*.*",Multiselect=true})
                if(picker.ShowDialog(owner)==DialogResult.OK)AddCookieFiles(picker.FileNames);
        }
        static void ConfirmClear(Button button,Action clear)
        {
            string normal=button.Text;
            var timer=new Timer{Interval=3000};
            var elapsed=new Stopwatch();
            Action reset=()=>{timer.Stop();elapsed.Reset();button.Text=normal;};
            timer.Tick+=(s,e)=>reset();
            button.EnabledChanged+=(s,e)=>{if(!button.Enabled)reset();};
            button.VisibleChanged+=(s,e)=>{if(!button.Visible)reset();};
            button.Disposed+=(s,e)=>timer.Dispose();
            button.Click+=(s,e)=>{
                if(elapsed.IsRunning && elapsed.ElapsedMilliseconds<3000){reset();clear();return;}
                timer.Stop();elapsed.Restart();button.Text="确认清除？";timer.Start();
            };
        }
        void RefreshPlayback()
        {
            bool available=!busy && OutputExists(completedFile);
            foreach(Control control in new Control[]{glyph,mediaTitle})
            {
                control.Cursor=available?Cursors.Hand:Cursors.Default;
                tips.SetToolTip(control,available?"点击直接播放 / 打开已下载文件":null);
            }
        }
        static bool OutputExists(string path){return File.Exists(path)||Directory.Exists(path);}
        void OpenMedia(string path)
        {
            if(Directory.Exists(path)){OpenWithShell("explorer.exe",Arguments.Quote(path));return;}
            if(!File.Exists(path))return;
            string ext=Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
            if(!(" jpg jpeg png webp gif avif heif heic jxl mp4 mkv webm mov m4v avi flv ts mts m2ts mpg mpeg m2v vob wmv asf ogv 3gp 3g2 mp3 m4a aac opus ogg oga wav flac alac weba aif aiff amr ac3 eac3 wma ".Contains(" "+ext+" ")))
            {RevealFile(path);return;}
            OpenWithShell(path,"");
        }
        void OpenWithShell(string path,string args)
        {
            try{Process.Start(new ProcessStartInfo(path,args){UseShellExecute=true});}
            catch(Exception ex){SetError(ex.Message);}
        }
        void RevealFile(string path){if(OutputExists(path))OpenWithShell("explorer.exe","/select,"+Arguments.Quote(path));}
        void OpenFolder()
        {
            try
            {
                if(authorFolder!=null && Directory.Exists(authorFolder)){OpenMedia(authorFolder);return;}
                var directory=Directory.CreateDirectory(folder.Text);
                if(OutputExists(completedFile) && String.Equals(Path.GetDirectoryName(Path.GetFullPath(completedFile)).TrimEnd(Path.DirectorySeparatorChar),
                    directory.FullName.TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase))
                    RevealFile(completedFile);
                else OpenWithShell("explorer.exe",Arguments.Quote(directory.FullName));
            }
            catch(Exception ex){SetError(ex.Message);}
        }
    }
}
