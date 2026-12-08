using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using ERSoftSMSBox.Updates;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

internal static class UpdateTestFiles
{
    internal static string AppDirectory => new[] { TestContext.CurrentContext.TestDirectory,
        Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,"..","..","ERSoftSMSBox","debug")),
        Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,"..","..","..","..","bin","Debug","net8.0-windows")) }
        .First(path=>File.Exists(Path.Combine(path,"ERSoftSMSBox.exe")));
    internal static string Zip(string directory,string? omit=null,string? extra=null)
    {
        Directory.CreateDirectory(directory); string path=Path.Combine(directory,Guid.NewGuid().ToString("N")+".zip");
        using ZipArchive archive=ZipFile.Open(path,ZipArchiveMode.Create);
        foreach(string name in UpdatePackage.Files.Where(name=>name!=omit)) archive.CreateEntryFromFile(Path.Combine(AppDirectory,name),name);
        if(extra is not null) { using StreamWriter writer=new(archive.CreateEntry(extra).Open()); writer.Write("outside package"); }
        return path;
    }
    internal static VersionInfo Info(string path)=>new(AppVersion.Current,"","",new FileInfo(path).Length);
}

[TestFixture]
public class UpdatePackageTests
{
    private string directory="";
    [SetUp] public void Setup()=>directory=Path.Combine(Path.GetTempPath(),"ERSoftUpdatePackageTests",Guid.NewGuid().ToString("N"));
    [Test] public async Task ValidFourFilePackageHasExpectedVersionAndSha256()
    {
        string zip=UpdateTestFiles.Zip(directory); string hash=await UpdatePackage.ValidateAsync(zip,UpdateTestFiles.Info(zip),CancellationToken.None);
        Assert.That(hash,Is.EqualTo(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(zip)))));
    }
    [TestCase("../templates.json")] [TestCase("database.dat")] [TestCase("ERSoftSMSBox.dll")]
    public void ExtraTraversingOrDuplicateFilesAreRejected(string extra)
    {
        string zip=UpdateTestFiles.Zip(directory,extra:extra);
        Assert.ThrowsAsync<InvalidDataException>(()=>UpdatePackage.ValidateAsync(zip,UpdateTestFiles.Info(zip),CancellationToken.None));
    }
    [Test] public void MissingFileWrongVersionAndWrongChecksumAreRejected()
    {
        string zip=UpdateTestFiles.Zip(directory);
        Assert.ThrowsAsync<InvalidDataException>(()=>UpdatePackage.ValidateAsync(zip,UpdateTestFiles.Info(zip) with {Version="99.0.0"},CancellationToken.None));
        Assert.ThrowsAsync<InvalidDataException>(()=>UpdatePackage.ValidateAsync(zip,UpdateTestFiles.Info(zip) with {Sha256=new string('0',64)},CancellationToken.None));
        string missing=UpdateTestFiles.Zip(directory,omit:"ERSoftSMSBox.exe");
        Assert.ThrowsAsync<InvalidDataException>(()=>UpdatePackage.ValidateAsync(missing,UpdateTestFiles.Info(missing),CancellationToken.None));
    }
    [Test] public async Task VerifiedDownloadUsesAuthenticatedRequestsAndInvalidDownloadIsRemoved()
    {
        string zip=UpdateTestFiles.Zip(directory); byte[] bytes=await File.ReadAllBytesAsync(zip);
        using var handler=new SmsSendServiceTests.ScriptedHandler(request=>new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)});
        using UpdateService service=new("https://updates.example.test",new HttpClient(handler));
        string output=Path.Combine(directory,"download.zip");
        await service.DownloadVerifiedAsync(output,UpdateTestFiles.Info(zip),null,CancellationToken.None);
        Assert.That(await File.ReadAllBytesAsync(output),Is.EqualTo(bytes));
        Assert.ThrowsAsync<InvalidDataException>(()=>service.DownloadVerifiedAsync(output,UpdateTestFiles.Info(zip) with {FileSize=1},null,CancellationToken.None));
        Assert.That(File.Exists(output),Is.False);
    }

    [TestCase(false)] [TestCase(true)]
    public void InstallerCopiesOnlyAppFilesAndRollsBackIfOneFileIsLocked(bool lockLastFile)
    {
        string root=Path.Combine(directory,"Samet's install"); Directory.CreateDirectory(root);
        foreach(string name in UpdatePackage.Files) File.WriteAllText(Path.Combine(root,name),"old-"+name);
        File.WriteAllText(Path.Combine(root,"templates.json"),"keep user templates");
        string zip=UpdateTestFiles.Zip(directory),script=Path.Combine(directory,"apply.ps1");
        string extract=Path.Combine(Path.GetTempPath(),"ERSoftExtract_"+Guid.NewGuid().ToString("N"));
        string hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip)));
        File.WriteAllText(script,UpdateInstallerScript.Create(zip,root,Path.Combine(root,"ERSoftSMSBox.exe"),extract,int.MaxValue,AppVersion.Current,hash,false,"",restart:false,showErrors:false));
        using FileStream? held=lockLastFile ? new(Path.Combine(root,"ERSoftSMSBox.deps.json"),FileMode.Open,FileAccess.Read,FileShare.Read) : null;
        ProcessStartInfo start=new("powershell.exe") {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script}) start.ArgumentList.Add(arg);
        using Process process=Process.Start(start)!;
        Task<string> output=process.StandardOutput.ReadToEndAsync(),errors=process.StandardError.ReadToEndAsync();
        Assert.That(process.WaitForExit(20000),Is.True,"Installer timed out");
        Assert.That(process.ExitCode,Is.EqualTo(lockLastFile ? 1 : 0),output.GetAwaiter().GetResult()+errors.GetAwaiter().GetResult());
        foreach(string name in UpdatePackage.Files)
            Assert.That(File.ReadAllBytes(Path.Combine(root,name)),Is.EqualTo(lockLastFile ? System.Text.Encoding.UTF8.GetBytes("old-"+name) : File.ReadAllBytes(Path.Combine(UpdateTestFiles.AppDirectory,name))),name);
        Assert.That(File.ReadAllText(Path.Combine(root,"templates.json")),Is.EqualTo("keep user templates"));
        Assert.That(Directory.Exists(extract),Is.False);
    }

    [Test] public void InstallerSignalsReadinessAndAbortsWithoutChangingFilesWhileAppIsStillRunning()
    {
        string root=Path.Combine(directory,"waiting install"); Directory.CreateDirectory(root);
        foreach(string name in UpdatePackage.Files) File.WriteAllText(Path.Combine(root,name),"original");
        string zip=UpdateTestFiles.Zip(directory),script=Path.Combine(directory,"wait.ps1"),ready=Path.Combine(directory,"ready"),abort=Path.Combine(directory,"abort");
        string extract=Path.Combine(Path.GetTempPath(),"ERSoftExtract_"+Guid.NewGuid().ToString("N"));
        File.WriteAllText(script,UpdateInstallerScript.Create(zip,root,Path.Combine(root,"ERSoftSMSBox.exe"),extract,Environment.ProcessId,
            AppVersion.Current,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(zip))),false,"",restart:false,showErrors:false,readyFile:ready,abortFile:abort));
        ProcessStartInfo start=new("powershell.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",script}) start.ArgumentList.Add(arg);
        using Process process=Process.Start(start)!;
        Task<string> output=process.StandardOutput.ReadToEndAsync(),errors=process.StandardError.ReadToEndAsync();
        Stopwatch watch=Stopwatch.StartNew();
        while(!File.Exists(ready) && !process.HasExited && watch.Elapsed.TotalSeconds<10) Thread.Sleep(20);
        bool signalled=File.Exists(ready);
        File.WriteAllText(abort,"abort");
        Assert.That(process.WaitForExit(10000),Is.True);
        Assert.That(signalled,Is.True,output.GetAwaiter().GetResult()+errors.GetAwaiter().GetResult());
        Assert.That(process.ExitCode,Is.EqualTo(1));
        foreach(string name in UpdatePackage.Files) Assert.That(File.ReadAllText(Path.Combine(root,name)),Is.EqualTo("original"));
        Assert.That(Directory.Exists(extract),Is.False);
    }
}
