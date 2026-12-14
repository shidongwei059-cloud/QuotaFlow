using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;

namespace QuotaFlow
{
    public class Settings
    {
        public string Mode="实时输出", Appearance="透明玻璃", Effect="绸带", Desktop="关闭", Screen="";
        public bool Smart=true, Pill, Badge=true, Hover=true, Animate=true, Privacy, Next=true, Alerts=true;
        public bool Project=true, Elapsed=true, Summary=true, Tokens=true, SpeedInfo=true, Children=true, Output;
        public double Minimum=350, Maximum=650, Compact=550, Width=560, Height=560, BadgeWidth=232;
        public double Speed=1, Clarity=.85, Edge=.6, Radius=30, DesktopX=-1, DesktopY=-1;
        public string Tool="全部", ProjectHash="", SessionHash="", BadgeMode="额度";
        public string[] Custom={"今日用量","缓存率"};
        [ScriptIgnore] public bool Motion { get { return Animate && SystemParameters.ClientAreaAnimation; } }

        static string FileName { get { return Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData),"QuotaFlow","preferences.json"); } }

        public static string Hash(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";
            using (var sha=SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(value)));
        }

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FileName))
                {
                    var cfg=new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FileName));
                    if (cfg!=null && cfg.Width>=420 && cfg.Width<=1000 && cfg.Height>=260 && cfg.Height<=900 &&
                        cfg.Custom!=null && cfg.Custom.Length>=2 && cfg.Custom.Length<=3 && cfg.Speed>=.3 && cfg.Speed<=2)
                        return cfg;
                }
            }
            catch (Exception) { }
            return new Settings();
        }

        public bool Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FileName));
                File.WriteAllText(FileName,new JavaScriptSerializer().Serialize(this));
                return true;
            }
            catch (Exception) { return false; }
        }
    }
}
