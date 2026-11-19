CREATE OR ALTER FUNCTION dbo.fn_SchedulerVersion(@version varbinary(8)) RETURNS varchar(24)
AS BEGIN RETURN CAST(N'' AS xml).value('xs:base64Binary(sql:variable("@version"))','varchar(24)'); END;
GO
CREATE OR ALTER PROCEDURE dbo.usp_Scheduler_Configure @DatabaseName sysname,@AllowInitialize bit=0
AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 IF DB_ID(@DatabaseName) IS NULL OR DB_ID(@DatabaseName)<=4 THROW 50500,'Invalid scheduler business database.',1;
 BEGIN TRAN;
 DECLARE @current nvarchar(256)=(SELECT SettingValue FROM dbo.SchedulerTasks WITH(UPDLOCK,HOLDLOCK) WHERE RecordKind=N'SETTING' AND Name=N'BusinessDatabase');
 IF @current IS NULL
 BEGIN
  IF @AllowInitialize=0 THROW 50500,'Scheduler binding is missing. Run the explicit migration/setup command.',1;
  INSERT dbo.SchedulerTasks(RecordKind,EntityId,TenantId,Name,SettingValue,CreatedUtc,UpdatedUtc,UpdatedBy)
  VALUES(N'SETTING',NEWID(),0,N'BusinessDatabase',@DatabaseName,SYSUTCDATETIME(),SYSUTCDATETIME(),N'SYSTEM: database binding');
 END
 ELSE IF @current<>@DatabaseName THROW 50500,'Scheduler database binding does not match the configured business database.',1;
 COMMIT;
END;
GO
CREATE OR ALTER PROCEDURE dbo.usp_Scheduler_CatalogSync @CatalogJson nvarchar(max)
AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;
 IF ISJSON(@CatalogJson)<>1 THROW 50500,'Invalid registered job catalog.',1;
 DECLARE @catalog table(Handler nvarchar(100) PRIMARY KEY,Name nvarchar(120),Module nvarchar(100),Description nvarchar(500),SystemOnly bit,[ReadOnly] bit,ConcurrencyKey nvarchar(100));
 INSERT @catalog SELECT Handler,Name,Module,Description,SystemOnly,[ReadOnly],ConcurrencyKey
 FROM OPENJSON(@CatalogJson) WITH(Handler nvarchar(100) '$.key',Name nvarchar(120) '$.name',Module nvarchar(100) '$.module',Description nvarchar(500) '$.description',
  SystemOnly bit '$.systemOnly',[ReadOnly] bit '$.readOnly',ConcurrencyKey nvarchar(100) '$.concurrencyKey');
 IF NOT EXISTS(SELECT 1 FROM @catalog) OR (SELECT COUNT(*) FROM @catalog)>100 OR EXISTS(SELECT 1 FROM @catalog WHERE NULLIF(Handler,N'') IS NULL OR Name IS NULL OR Module IS NULL OR SystemOnly IS NULL)
  THROW 50500,'Invalid registered job catalog.',1;
 BEGIN TRAN;
 DECLARE @lock int;EXEC @lock=sys.sp_getapplock @Resource=N'AccountsScheduler:Catalog',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
 IF @lock<0 THROW 50509,'Scheduler catalog is busy.',1;
 UPDATE target SET Name=source.Name,Module=source.Module,Description=source.Description,SystemOnly=source.SystemOnly,[ReadOnly]=source.[ReadOnly],ConcurrencyKey=source.ConcurrencyKey,Enabled=1,UpdatedUtc=SYSUTCDATETIME()
 FROM dbo.SchedulerTasks target JOIN @catalog source ON source.Handler=target.Handler WHERE target.RecordKind=N'CATALOG';
 INSERT dbo.SchedulerTasks(RecordKind,EntityId,TenantId,Handler,Name,Module,Description,SystemOnly,[ReadOnly],ConcurrencyKey,Enabled,CreatedUtc,UpdatedUtc,UpdatedBy)
 SELECT N'CATALOG',NEWID(),0,Handler,Name,Module,Description,SystemOnly,[ReadOnly],ConcurrencyKey,1,SYSUTCDATETIME(),SYSUTCDATETIME(),N'SYSTEM: registered catalog'
 FROM @catalog source WHERE NOT EXISTS(SELECT 1 FROM dbo.SchedulerTasks target WHERE target.RecordKind=N'CATALOG' AND target.Handler=source.Handler);
 COMMIT;
END;
GO
CREATE OR ALTER PROCEDURE dbo.usp_Scheduler_Authorize @TenantId int,@Actor nvarchar(450),@Route nvarchar(200),@Action nvarchar(10),@Allowed bit OUTPUT
AS
BEGIN
 SET NOCOUNT ON;SET @Allowed=0;
 IF @TenantId<=0 RETURN;
 DECLARE @database sysname=(SELECT SettingValue FROM dbo.SchedulerTasks WHERE RecordKind=N'SETTING' AND Name=N'BusinessDatabase');
 IF @database IS NULL THROW 50500,'Scheduler database binding is missing.',1;
 DECLARE @sql nvarchar(max)=N'SELECT @allowed=CASE WHEN EXISTS(SELECT 1 FROM '+QUOTENAME(@database)+N'.dbo.AspNetUsers account
 JOIN '+QUOTENAME(@database)+N'.dbo.Tenants tenant ON tenant.Id=account.TenantId AND tenant.IsActive=1
 JOIN '+QUOTENAME(@database)+N'.dbo.TenantMenuPermissions ceiling ON ceiling.TenantId=tenant.Id AND ceiling.IsAllow=1 AND ceiling.CanView=1
 JOIN '+QUOTENAME(@database)+N'.dbo.Menus menu ON menu.Id=ceiling.MenuId AND menu.IsActive=1 AND menu.Route=@route
 WHERE account.Id=@actor AND account.TenantId=@tenant AND account.IsTenantAdmin=1 AND account.IsSuperAdmin=0
 AND (account.LockoutEnd IS NULL OR account.LockoutEnd<=SYSUTCDATETIME())
 AND (@action=N''VIEW'' OR (@action=N''ADD'' AND ceiling.CanAdd=1) OR (@action=N''EDIT'' AND ceiling.CanEdit=1))) THEN 1 ELSE 0 END';
 EXEC sys.sp_executesql @sql,N'@allowed bit OUTPUT,@route nvarchar(200),@actor nvarchar(450),@tenant int,@action nvarchar(10)',@Allowed OUTPUT,@Route,@Actor,@TenantId,@Action;
END;
GO
CREATE OR ALTER PROCEDURE dbo.usp_Scheduler_ActiveTenant @TenantId int,@Active bit OUTPUT
AS
BEGIN
 SET NOCOUNT ON;SET @Active=0;
 DECLARE @database sysname=(SELECT SettingValue FROM dbo.SchedulerTasks WHERE RecordKind=N'SETTING' AND Name=N'BusinessDatabase');
 IF @database IS NULL THROW 50500,'Scheduler database binding is missing.',1;
 DECLARE @sql nvarchar(max)=N'SELECT @active=CASE WHEN EXISTS(SELECT 1 FROM '+QUOTENAME(@database)+N'.dbo.Tenants WHERE Id=@tenant AND IsActive=1) THEN 1 ELSE 0 END';
 EXEC sys.sp_executesql @sql,N'@active bit OUTPUT,@tenant int',@Active OUTPUT,@TenantId;
END;
GO
CREATE OR ALTER PROCEDURE dbo.usp_Scheduler_Next
 @JobRecordId bigint=NULL,@InputJson nvarchar(max)=NULL,@TenantId int=NULL,@AfterUtc datetime2,@NextUtc datetime2 OUTPUT
AS
BEGIN
 SET NOCOUNT ON;SET @NextUtc=NULL;
 DECLARE @mode nvarchar(30),@days int,@minutes int,@day int,@weekday int,@time time(0),@start datetime2,@managed nvarchar(100);
 IF @JobRecordId IS NOT NULL
  SELECT @TenantId=TenantId,@mode=Mode,@days=IntervalDays,@minutes=IntervalMinutes,@day=DayOfMonth,@weekday=DayOfWeek,@time=TRY_CONVERT(time(0),[Time]),@start=StartLocal,@managed=ManagedKey
  FROM dbo.SchedulerTasks WHERE RecordId=@JobRecordId AND RecordKind=N'JOB';
 ELSE SELECT @mode=Mode,@days=IntervalDays,@minutes=IntervalMinutes,@day=DayOfMonth,@weekday=DayOfWeek,@time=TRY_CONVERT(time(0),[Time]),@start=StartLocal,@managed=ManagedKey
  FROM OPENJSON(@InputJson) WITH(Mode nvarchar(30) '$.mode',IntervalDays int '$.intervalDays',IntervalMinutes int '$.intervalMinutes',DayOfMonth int '$.dayOfMonth',DayOfWeek int '$.dayOfWeek',[Time] nvarchar(5) '$.time',StartLocal datetime2 '$.startLocal',ManagedKey nvarchar(100) '$.managedKey');
 IF @mode IS NULL OR @start IS NULL RETURN;
 DECLARE @anchor datetime2=CAST(@start AT TIME ZONE 'Pakistan Standard Time' AT TIME ZONE 'UTC' AS datetime2);
 IF @mode=N'Once' BEGIN IF @anchor>@AfterUtc SET @NextUtc=@anchor;RETURN;END;
 IF @mode IN(N'IntervalDays',N'IntervalMinutes')
 BEGIN
  IF @anchor>@AfterUtc SET @NextUtc=@anchor;
  ELSE IF @mode=N'IntervalDays'
   SET @NextUtc=DATEADD(day,CONVERT(int,DATEDIFF_BIG(nanosecond,@anchor,@AfterUtc)/(CONVERT(bigint,@days)*86400000000000)+1)*@days,@anchor);
  ELSE SET @NextUtc=DATEADD(minute,CONVERT(int,DATEDIFF_BIG(nanosecond,@anchor,@AfterUtc)/(CONVERT(bigint,@minutes)*60000000000)+1)*@minutes,@anchor);
  RETURN;
 END;
 DECLARE @lower datetime2=CASE WHEN @AfterUtc>=@anchor THEN @AfterUtc ELSE DATEADD(nanosecond,-100,@anchor) END;
 DECLARE @local datetime2=CAST(@lower AT TIME ZONE 'UTC' AT TIME ZONE 'Pakistan Standard Time' AS datetime2);
 DECLARE @date datetime2=CONVERT(date,@local),@candidate datetime2,@utc datetime2,@offset int=DATEPART(hour,@time)*60+DATEPART(minute,@time);
 IF @mode=N'Hourly'
 BEGIN
  SET @candidate=DATEADD(minute,DATEPART(hour,@local)*60+DATEPART(minute,@time),@date);
  SET @utc=CAST(@candidate AT TIME ZONE 'Pakistan Standard Time' AT TIME ZONE 'UTC' AS datetime2);
  IF @utc<=@lower SET @utc=DATEADD(hour,1,@utc);SET @NextUtc=@utc;RETURN;
 END;
 IF @mode=N'Daily'
 BEGIN
  SET @candidate=DATEADD(minute,@offset,@date);SET @utc=CAST(@candidate AT TIME ZONE 'Pakistan Standard Time' AT TIME ZONE 'UTC' AS datetime2);
  IF @utc<=@lower SET @utc=DATEADD(day,1,@utc);SET @NextUtc=@utc;RETURN;
 END;
 IF @mode=N'Weekly'
 BEGIN
  SET @candidate=DATEADD(minute,@offset,DATEADD(day,(@weekday-(DATEDIFF(day,'19000107',@date)%7)+7)%7,@date));
  SET @utc=CAST(@candidate AT TIME ZONE 'Pakistan Standard Time' AT TIME ZONE 'UTC' AS datetime2);
  IF @utc<=@lower SET @utc=DATEADD(day,7,@utc);SET @NextUtc=@utc;RETURN;
 END;
 IF @mode<>N'Monthly' THROW 50500,'Unsupported schedule frequency.',1;
 DECLARE @overrides table([Year] int,[Month] int,OpenDay int);
 IF @managed=N'assessment-monthly'
 BEGIN
  DECLARE @database sysname=(SELECT SettingValue FROM dbo.SchedulerTasks WHERE RecordKind=N'SETTING' AND Name=N'BusinessDatabase');
  DECLARE @sql nvarchar(max)=N'SELECT TOP(1) @day=OpenDay FROM '+QUOTENAME(@database)+N'.dbo.AssessmentBonusRules WHERE TenantId=@tenant AND IsActive=1 ORDER BY Id';
  SET @day=NULL;EXEC sys.sp_executesql @sql,N'@day int OUTPUT,@tenant int',@day OUTPUT,@TenantId;
  IF @day IS NULL RETURN;
  SET @sql=N'SELECT AssessmentYear,CONVERT(int,AssessmentMonth),CONVERT(int,OpenDay) FROM '+QUOTENAME(@database)+N'.dbo.AssessmentSchedules WHERE TenantId=@tenant AND IsActive=1';
  INSERT @overrides EXEC sys.sp_executesql @sql,N'@tenant int',@TenantId;
 END;
 DECLARE @month datetime2=DATEFROMPARTS(YEAR(@local),MONTH(@local),1),@i int=0,@effective int;
 WHILE @i<24
 BEGIN
  SET @effective=@day;
  IF @managed=N'assessment-monthly'
  BEGIN
   SET @effective=COALESCE((SELECT OpenDay FROM @overrides WHERE [Year]=YEAR(@month) AND [Month]=MONTH(@month)),@day);
   IF @effective>DAY(EOMONTH(@month)) SET @effective=DAY(EOMONTH(@month));
  END;
  IF @effective BETWEEN 1 AND DAY(EOMONTH(@month))
  BEGIN
   SET @candidate=DATEADD(minute,@offset,DATEADD(day,@effective-1,@month));
   SET @utc=CAST(@candidate AT TIME ZONE 'Pakistan Standard Time' AT TIME ZONE 'UTC' AS datetime2);
   IF @utc>@lower BEGIN SET @NextUtc=@utc;RETURN;END;
  END;
  SET @month=DATEADD(month,1,@month);SET @i+=1;
 END;
END;
GO
CREATE OR ALTER PROCEDURE dbo.usp_Scheduler_Sync @JobId uniqueidentifier
AS
BEGIN
 SET NOCOUNT ON;SET XACT_ABORT ON;BEGIN TRAN;
 DECLARE @record bigint,@enabled bit,@revision int,@runtime int,@policy nvarchar(20),@start datetime2,@due datetime2,@after datetime2,@now datetime2=SYSUTCDATETIME();
 SELECT @record=RecordId,@enabled=Enabled,@revision=Revision,@runtime=RuntimeRevision,@policy=MisfirePolicy,@start=StartLocal
 FROM dbo.SchedulerTasks WITH(UPDLOCK,HOLDLOCK) WHERE RecordKind=N'JOB' AND EntityId=@JobId;
 IF @record IS NOT NULL AND @revision<>@runtime
 BEGIN
  IF @enabled=1
  BEGIN
   SET @after=DATEADD(nanosecond,-100,CAST(@start AT TIME ZONE 'Pakistan Standard Time' AT TIME ZONE 'UTC' AS datetime2));
   EXEC dbo.usp_Scheduler_Next @JobRecordId=@record,@AfterUtc=@after,@NextUtc=@due OUTPUT;
   IF @policy=N'Skip' AND @due<=@now EXEC dbo.usp_Scheduler_Next @JobRecordId=@record,@AfterUtc=@now,@NextUtc=@due OUTPUT;
  END;
  UPDATE dbo.SchedulerTasks SET NextRunUtc=@due,RuntimeRevision=@revision WHERE RecordId=@record;
 END;
 COMMIT;
END;
GO
CREATE OR ALTER PROCEDURE dbo.usp_Scheduler_NextPublic @JobId uniqueidentifier=NULL,@TenantId int,@InputJson nvarchar(max)=NULL,@AfterUtc datetime2,@NextUtc datetime2 OUTPUT
AS
BEGIN
 SET NOCOUNT ON;
 DECLARE @record bigint=(SELECT RecordId FROM dbo.SchedulerTasks WHERE RecordKind=N'JOB' AND EntityId=@JobId AND TenantId=@TenantId);
 EXEC dbo.usp_Scheduler_Next @JobRecordId=@record,@InputJson=@InputJson,@TenantId=@TenantId,@AfterUtc=@AfterUtc,@NextUtc=@NextUtc OUTPUT;
END;
