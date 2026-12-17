using Accounts.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Accounts.Migrations;

/// <summary>
/// Stores the allowed status choices for each Billing Services workflow.
/// Status captions and colours remain sourced from the Process 20 status master.
/// </summary>
[DbContext(typeof(ApplicationDbContext))]
[Migration("20261211120000_AddBillingWorkflowStatusOptions")]
public sealed class AddBillingWorkflowStatusOptions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF OBJECT_ID(N'dbo.tblBillingWorkflowStatusOption', N'U') IS NULL
            BEGIN
                CREATE TABLE dbo.tblBillingWorkflowStatusOption
                (
                    Id           int IDENTITY(1,1) NOT NULL
                        CONSTRAINT PK_tblBillingWorkflowStatusOption PRIMARY KEY,
                    WorkflowKey  nvarchar(50) NOT NULL,
                    StatusId     int NOT NULL,
                    DisplayOrder int NOT NULL,
                    IsActive     bit NOT NULL
                        CONSTRAINT DF_tblBillingWorkflowStatusOption_IsActive DEFAULT (1),
                    CreatedDate  datetime2(0) NOT NULL
                        CONSTRAINT DF_tblBillingWorkflowStatusOption_CreatedDate DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT UQ_tblBillingWorkflowStatusOption_Workflow_Status
                        UNIQUE (WorkflowKey, StatusId)
                );

                CREATE INDEX IX_tblBillingWorkflowStatusOption_Workflow_Active_Order
                    ON dbo.tblBillingWorkflowStatusOption (WorkflowKey, IsActive, DisplayOrder)
                    INCLUDE (StatusId);
            END;

            DECLARE @ReProcess TABLE (StatusId int NOT NULL PRIMARY KEY);
            INSERT INTO @ReProcess (StatusId)
            VALUES (1074), (1072), (1048), (19), (1077), (1078), (1079),
                   (1080), (1059), (1089), (1091), (1090), (1098), (1097);

            MERGE dbo.tblBillingWorkflowStatusOption AS target
            USING
            (
                SELECT
                    N'REPROCESS' AS WorkflowKey,
                    requested.StatusId,
                    CASE UPPER(LTRIM(RTRIM(COALESCE(statusRow.StatusName, N''))))
                        WHEN N'PENDING'        THEN 10
                        WHEN N'UNDER-PROCESS'  THEN 20
                        WHEN N'PAID'           THEN 30
                        WHEN N'CLEARED'        THEN 40
                        WHEN N'NFA'            THEN 50
                        WHEN N'CALL'           THEN 60
                        WHEN N'IMS UPDATED'    THEN 70
                        WHEN N'NON ECONOMICAL' THEN 80
                        WHEN N'PR-PAID'        THEN 90
                        WHEN N'APPEAL'         THEN 100
                        WHEN N'RE BILL'        THEN 110
                        WHEN N'RE SUBMIT'      THEN 120
                        WHEN N'ADJUSTED'       THEN 130
                        WHEN N'SECONDARY (M)'  THEN 140
                        ELSE 1000 + requested.StatusId
                    END AS DisplayOrder
                FROM @ReProcess requested
                OUTER APPLY
                (
                    SELECT TOP (1) v.StatusName
                    FROM dbo.vgetProcessStatus v
                    WHERE v.ProcessId = 20
                      AND v.StatusId = requested.StatusId
                ) statusRow
            ) AS source
            ON target.WorkflowKey = source.WorkflowKey
            AND target.StatusId = source.StatusId
            WHEN MATCHED THEN
                UPDATE SET DisplayOrder = source.DisplayOrder, IsActive = 1
            WHEN NOT MATCHED THEN
                INSERT (WorkflowKey, StatusId, DisplayOrder, IsActive)
                VALUES (source.WorkflowKey, source.StatusId, source.DisplayOrder, 1);

            UPDATE optionRow
            SET IsActive = 0
            FROM dbo.tblBillingWorkflowStatusOption optionRow
            WHERE optionRow.WorkflowKey = N'REPROCESS'
              AND NOT EXISTS
                  (SELECT 1 FROM @ReProcess expected WHERE expected.StatusId = optionRow.StatusId);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            IF OBJECT_ID(N'dbo.tblBillingWorkflowStatusOption', N'U') IS NOT NULL
                DROP TABLE dbo.tblBillingWorkflowStatusOption;
            """);
    }
}
