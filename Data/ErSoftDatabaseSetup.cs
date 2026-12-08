using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace ERSoftSMSBox.Data;

internal static class ErSoftDatabaseSetup
{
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
        if(!IsTarget(settings.Database) || !BBSoftRepository.IsSafeIdentifier(source)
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
    }
}
