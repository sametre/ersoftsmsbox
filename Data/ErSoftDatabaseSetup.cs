using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox.Data;

internal static class ErSoftDatabaseSetup
{
    internal static async Task UpgradeAsync(DatabaseSettings settings,CancellationToken token,bool force=false)
    {
        if(!IsTarget(settings.Database))throw new ArgumentException("Geçerli bir ERSoftSMS hedefi seçin.");
        await using SqlConnection connection=new(settings.CreateConnectionString());
        await connection.OpenAsync(token).ConfigureAwait(false);
        if(!force)
        {
            using SqlCommand version=new("IF OBJECT_ID(N'app.SchemaInfo',N'U') IS NULL SELECT 0 ELSE EXEC(N'SELECT SchemaVersion FROM app.SchemaInfo WHERE Id=1')",connection);
            if(await version.ExecuteScalarAsync(token).ConfigureAwait(false) is int current&&current>=33)return;
        }
        using SqlCommand sourceCommand=new("SELECT TOP(1) referenced_database_name FROM sys.sql_expression_dependencies WHERE referencing_id=OBJECT_ID(N'dbo.trPaymentHeader') AND referenced_entity_name=N'trPaymentHeader'",connection);
        string source=Convert.ToString(await sourceCommand.ExecuteScalarAsync(token).ConfigureAwait(false)) ?? "";
        if(!ErSoftSql.IsSafeIdentifier(source))throw new InvalidDataException("EVDUNYASI kaynak bağlantısı doğrulanamadı. Otomatik kurulumu yeniden çalıştırın.");
        using Stream stream=typeof(ErSoftDatabaseSetup).Assembly.GetManifestResourceStream("ERSoftSMSBox.FastData.sql")!;
        using StreamReader reader=new(stream);
        string sql=(await reader.ReadToEndAsync(token).ConfigureAwait(false)).Replace("[__SOURCE__]","["+source+"]",StringComparison.Ordinal);
        foreach(string batch in Regex.Split(sql,@"^\s*GO\s*$",RegexOptions.Multiline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
        {
            if(string.IsNullOrWhiteSpace(batch))continue;
            using SqlCommand command=new(batch,connection){CommandTimeout=DatabaseSettings.QueryTimeoutSeconds};
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        using Stream syncStream=typeof(ErSoftDatabaseSetup).Assembly.GetManifestResourceStream("ERSoftSMSBox.Sync.sql")!;
        using StreamReader syncReader=new(syncStream);
        string sync=(await syncReader.ReadToEndAsync(token).ConfigureAwait(false)).Replace("[EVDUNYASI]","["+source+"]",StringComparison.Ordinal);
        foreach(string batch in Regex.Split(sync,@"^\s*GO\s*$",RegexOptions.Multiline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
        {
            if(string.IsNullOrWhiteSpace(batch))continue;
            using SqlCommand command=new(batch,connection){CommandTimeout=DatabaseSettings.QueryTimeoutSeconds};
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        using (SqlCommand refresh=new("EXEC app.usp_RefreshFinance @Force=1;",connection){CommandTimeout=DatabaseSettings.QueryTimeoutSeconds})
            await refresh.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        using SqlCommand mark=new("""
            IF OBJECT_ID(N'app.SchemaInfo',N'U') IS NULL CREATE TABLE app.SchemaInfo(Id int NOT NULL PRIMARY KEY,SchemaVersion int NOT NULL);
            IF EXISTS(SELECT 1 FROM app.SchemaInfo WHERE Id=1)UPDATE app.SchemaInfo SET SchemaVersion=33 WHERE Id=1;
            ELSE INSERT app.SchemaInfo VALUES(1,33);
            """,connection);
        await mark.ExecuteNonQueryAsync(token).ConfigureAwait(false);
    }
    internal static bool IsTarget(string name) => Regex.IsMatch(name,@"\AERSoftSMS(?:_[A-Za-z0-9_]+)?\z",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);

    internal static async Task<string> DiscoverLocalServerAsync(DatabaseSettings settings,CancellationToken token)
    {
        HashSet<string> candidates=new(StringComparer.OrdinalIgnoreCase){"."};
        foreach(var view in new[]{Microsoft.Win32.RegistryView.Registry64,Microsoft.Win32.RegistryView.Registry32})
        {
            try
            {
                using var registry=Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine,view);
                using var instances=registry.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL");
                foreach(string instance in instances?.GetValueNames() ?? [])
                    candidates.Add(instance.Equals("MSSQLSERVER",StringComparison.OrdinalIgnoreCase) ? "." : @".\"+instance);
            }
            catch(Exception e) when(e is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
        }
        var found=await Task.WhenAll(candidates.Select(async server=>
        {
            var builder=new SqlConnectionStringBuilder((settings with {Server=server,Database="master",WindowsAuthentication=true,UserName="",Password=""}).CreateConnectionString()) {ConnectTimeout=3};
            await using SqlConnection connection=new(builder.ConnectionString);
            try
            {
                await connection.OpenAsync(token).ConfigureAwait(false);
                using SqlCommand command=new("SELECT HAS_DBACCESS(N'EVDUNYASI')",connection){CommandTimeout=5};
                return await command.ExecuteScalarAsync(token).ConfigureAwait(false) is int access && access==1 ? server : null;
            }
            catch(SqlException) {return null;}
        })).ConfigureAwait(false);
        string[] matches=found.OfType<string>().ToArray();
        return matches.Length switch {
            1=>matches[0],
            0=>throw new InvalidDataException("Bu bilgisayarda Windows hesabıyla erişilen EVDUNYASI bulunamadı. SSMS'teki sunucu adını SQL sunucusu alanına yazın."),
            _=>throw new InvalidDataException("Birden fazla EVDUNYASI bulundu. SSMS'te kullandığınız sunucu adını seçin: "+string.Join(", ",matches))
        };
    }

    internal static async Task SetupAsync(DatabaseSettings settings,string source,CancellationToken token)
    {
        if(!IsTarget(settings.Database) || !ErSoftSql.IsSafeIdentifier(source)
            || source.Equals(settings.Database,StringComparison.OrdinalIgnoreCase) || source.Contains("ERSoftSMS",StringComparison.OrdinalIgnoreCase)
            || settings.Database.Contains("EVDUNYASI",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Hedef ERSoftSMS, kaynak ayrı bir EVDUNYASI veritabanı olmalıdır.");
        await using SqlConnection connection=new((settings with { Database="master" }).CreateConnectionString());
        await connection.OpenAsync(token).ConfigureAwait(false);
        using(SqlCommand check=new("SELECT HAS_DBACCESS(@Source)",connection))
        {
            check.Parameters.AddWithValue("@Source",source);
            if(Convert.ToInt32(await check.ExecuteScalarAsync(token).ConfigureAwait(false) is int value ? value : 0)!=1)
                throw new InvalidDataException($"{source} bulunamadı veya erişim yok. SQL sunucusunu ve Windows hesabının yetkisini kontrol edin.");
        }
        using Stream stream=typeof(ErSoftDatabaseSetup).Assembly.GetManifestResourceStream("ERSoftSMSBox.DatabaseSetup.sql")
            ?? throw new InvalidOperationException("Veritabanı kurulum dosyası bulunamadı.");
        using StreamReader reader=new(stream);
        string script=(await reader.ReadToEndAsync(token).ConfigureAwait(false)).Replace("ERSoftSMS",settings.Database,StringComparison.Ordinal)
            .Replace("EVDUNYASI",source,StringComparison.Ordinal);
        foreach(string batch in Regex.Split(script,@"^\s*GO\s*$",RegexOptions.Multiline|RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
        {
            if(string.IsNullOrWhiteSpace(batch)) continue;
            using SqlCommand command=new(batch,connection){CommandTimeout=DatabaseSettings.QueryTimeoutSeconds};
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        await UpgradeAsync(settings,token,true).ConfigureAwait(false);
    }
}
