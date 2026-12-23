using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace QingDi;

static class Startup {
    const string Key=@"Software\Microsoft\Windows\CurrentVersion\Run",Name="QingDi";
    public static bool Enabled {
        get{using var k=Registry.CurrentUser.OpenSubKey(Key);return k?.GetValue(Name)!=null;}
        set{
            using var k=Registry.CurrentUser.CreateSubKey(Key);
            if(value)k.SetValue(Name,$"\"{Environment.ProcessPath}\" --tray");else k.DeleteValue(Name,false);
        }
    }
}

sealed class Settings {
    static string FileName=>Path.Combine(Local.Dir,"settings.json");
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
    static extern string SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id,uint flags,IntPtr token);

    public string Folder {get;set;}=SHGetKnownFolderPath(new("374DE290-123F-4565-9164-39C4925E467B"),0,0);
    public bool Images {get;set;}=true;
    public bool Videos {get;set;}=true;
    public bool Files {get;set;}=true;
    public int Seconds {get;set;}=12;
    [JsonIgnore] public bool Autostart {get=>Startup.Enabled;set=>Startup.Enabled=value;}

    public bool Wants(Item item)=>item.Kind switch {'I'=>Images,'V'=>Videos,_=>Files};
    public static Settings Load() {
        try{return JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(FileName))!;}
        catch{return new Settings();}
    }
    public void Save() {
        Directory.CreateDirectory(Local.Dir);
        File.WriteAllBytes(FileName,JsonSerializer.SerializeToUtf8Bytes(this));
    }
}
