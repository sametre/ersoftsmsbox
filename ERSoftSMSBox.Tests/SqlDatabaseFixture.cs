using Microsoft.Data.SqlClient;
using System.Text.RegularExpressions;
using ERSoftSMSBox.Data;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

internal sealed class SqlDatabaseFixture:IAsyncDisposable
{
    internal string Source {get;}="EVDUNYASI_NewFlow_"+Guid.NewGuid().ToString("N");
    internal string Target {get;}="ERSoftSMS_NewFlow_"+Guid.NewGuid().ToString("N");
    internal DatabaseSettings Settings {get;private set;}=null!;
    private SqlConnection? connection;
    internal static string Root
    {
        get{for(DirectoryInfo? p=new(Directory.GetCurrentDirectory());p is not null;p=p.Parent)if(File.Exists(Path.Combine(p.FullName,"ERSoftSMSBox.csproj")))return p.FullName;throw new DirectoryNotFoundException();}
    }
    internal async Task Start()
    {
        string? text=Environment.GetEnvironmentVariable("ERSOFT_TEST_SQL_CONNECTION");
        if(string.IsNullOrWhiteSpace(text))Assert.Ignore("Set ERSOFT_TEST_SQL_CONNECTION for isolated SQL fixtures.");
        var builder=new SqlConnectionStringBuilder(text);
        Settings=new(builder.DataSource,Target,WindowsAuthentication:builder.IntegratedSecurity,TrustServerCertificate:true);
        connection=new(new SqlConnectionStringBuilder(text){InitialCatalog="master"}.ConnectionString);await connection.OpenAsync();
        await Execute($"CREATE DATABASE [{Source}] COLLATE Latin1_General_100_CS_AS;");
        await Execute($"USE [{Source}]; "+File.ReadAllText(Path.Combine(Root,"ERSoftSMSBox.Tests","Fixtures","ERSoftSMS-Kaynak.sql")));
        await ErSoftDatabaseSetup.SetupAsync(Settings,Source,CancellationToken.None);
        await Execute($"USE [{Target}];");
    }
    internal async Task Execute(string sql){using SqlCommand cmd=new(sql,connection!){CommandTimeout=60};await cmd.ExecuteNonQueryAsync();}
    internal async Task<object?> Scalar(string sql){using SqlCommand cmd=new(sql,connection!){CommandTimeout=60};return await cmd.ExecuteScalarAsync();}
    public async ValueTask DisposeAsync()
    {
        if(connection is null)return;
        try
        {
            await Execute("USE master;");
            foreach(string name in new[]{Target,Source})
            {
                if(!Regex.IsMatch(name,@"\A(?:ERSoftSMS|EVDUNYASI)_NewFlow_[0-9a-f]{32}\z"))throw new InvalidOperationException("Invalid fixture cleanup name");
                await Execute($"IF DB_ID(N'{name}') IS NOT NULL BEGIN IF EXISTS(SELECT 1 FROM sys.databases WHERE name=N'{name}' AND state_desc=N'OFFLINE') ALTER DATABASE [{name}] SET ONLINE; ALTER DATABASE [{name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{name}]; END;");
            }
        }
        finally{await connection.DisposeAsync();}
    }
}
