-- ERSoftSMS-Kurulum.sql basariyla tamamlandiktan sonra calistirin.
-- SQL Server Agent ile musteri/ofis/iletisim aktarimini dakikada bir calistirir.
-- Finansal veriler canli gorunumlerdir; bu gorevi beklemeden guncellenir.
-- SQL Server Express'te SQL Server Agent yoktur; bu dosyayi kullanmayin.
-- Bu gorev SMS gondermez. Programa ERSoftSMS veri kaynagi ayrica baglanmalidir.
USE [msdb];
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF OBJECT_ID(N'ERSoftSMS.app.usp_SyncFromEvDunyasi',N'P') IS NULL
    THROW 51010,N'Once ERSoftSMS-Kurulum.sql dosyasini hatasiz tamamlayin.',1;
IF CONVERT(nvarchar(100),SERVERPROPERTY('Edition')) LIKE N'%Express%'
    THROW 51011,N'Express surumunde SQL Server Agent yok. Uygulama veya Windows Gorev Zamanlayici gerekir.',1;

DECLARE @job uniqueidentifier,@schedule int,@step int;
BEGIN TRY
    BEGIN TRANSACTION;
    SELECT @job=job_id FROM dbo.sysjobs WHERE name=N'ERSoftSMS - EVDUNYASI Senkronizasyon';
    IF @job IS NULL
    BEGIN
        EXEC dbo.sp_add_job @job_name=N'ERSoftSMS - EVDUNYASI Senkronizasyon',@enabled=1,
            @description=N'ERSoftSMS musteri/ofis/iletisim aktarimi. Kaynak EVDUNYASI salt okunur; SMS gondermez.',
            @job_id=@job OUTPUT;
        EXEC dbo.sp_add_jobserver @job_id=@job,@server_name=N'(LOCAL)';
    END;

    SELECT @step=step_id FROM dbo.sysjobsteps WHERE job_id=@job AND step_name=N'ERSoftSMS aktarim';
    IF @step IS NULL
        EXEC dbo.sp_add_jobstep @job_id=@job,@step_name=N'ERSoftSMS aktarim',@subsystem=N'TSQL',
            @database_name=N'ERSoftSMS',@command=N'EXEC app.usp_SyncFromEvDunyasi;',
            @on_success_action=1,@on_fail_action=2,@retry_attempts=0;
    ELSE
        EXEC dbo.sp_update_jobstep @job_id=@job,@step_id=@step,@subsystem=N'TSQL',
            @database_name=N'ERSoftSMS',@command=N'EXEC app.usp_SyncFromEvDunyasi;',
            @on_success_action=1,@on_fail_action=2,@retry_attempts=0;
    SELECT @step=step_id FROM dbo.sysjobsteps WHERE job_id=@job AND step_name=N'ERSoftSMS aktarim';
    EXEC dbo.sp_update_job @job_id=@job,@enabled=1,@start_step_id=@step;

    -- Yalniz bu goreve ait zamanlama guncellenir; baska gorevlerin zamanlamasi degismez.
    SELECT @schedule=s.schedule_id FROM dbo.sysschedules s JOIN dbo.sysjobschedules j ON j.schedule_id=s.schedule_id
        WHERE j.job_id=@job AND s.name=N'ERSoftSMS her dakika';
    IF @schedule IS NULL
    BEGIN
        EXEC dbo.sp_add_schedule @schedule_name=N'ERSoftSMS her dakika',@enabled=1,@freq_type=4,@freq_interval=1,
            @freq_subday_type=4,@freq_subday_interval=1,@active_start_time=000000,@active_end_time=235959,
            @schedule_id=@schedule OUTPUT;
        EXEC dbo.sp_attach_schedule @job_id=@job,@schedule_id=@schedule;
    END
    ELSE
    BEGIN
        IF EXISTS(SELECT 1 FROM dbo.sysjobschedules WHERE schedule_id=@schedule AND job_id<>@job)
            THROW 51012,N'ERSoftSMS zamanlamasi baska gorevle paylasilmis; otomatik degistirilmedi.',1;
        EXEC dbo.sp_update_schedule @schedule_id=@schedule,@enabled=1,@freq_type=4,@freq_interval=1,
            @freq_subday_type=4,@freq_subday_interval=1,@active_start_time=000000,@active_end_time=235959;
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

SELECT name,enabled FROM dbo.sysjobs WHERE job_id=@job;
-- Hizmet baslatilmaz: SQL Server Agent'in calisiyor oldugunu kontrol edin.
BEGIN TRY
    SELECT servicename,status_desc,startup_type_desc FROM sys.dm_server_services WHERE servicename LIKE N'SQL Server Agent%';
END TRY
BEGIN CATCH
    PRINT N'Hizmet durumunu okumaya yetki yok. SQL Server Configuration Manager uzerinden SQL Server Agent durumunu kontrol edin.';
END CATCH;
