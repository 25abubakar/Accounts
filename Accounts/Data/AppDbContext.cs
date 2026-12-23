using Accounts.Models;
using Accounts.Services.Interfaces;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Accounts.Data
{
    public class ApplicationDbContext : IdentityDbContext<ApplicationUser>
    {
        private readonly ITenantService? _tenantService;

        // Constructor used by the DI container (with tenant service)
        public ApplicationDbContext(
            DbContextOptions<ApplicationDbContext> options,
            ITenantService? tenantService = null)
            : base(options)
        {
            _tenantService = tenantService;
        }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            optionsBuilder.ConfigureWarnings(w =>
                w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
        }

        public DbSet<OrganizationTree>         OrganizationTree         => Set<OrganizationTree>();
        public DbSet<Vacancy>                  Vacancies                => Set<Vacancy>();
        public DbSet<StaffVacancy>            StaffVacancies            => Set<StaffVacancy>();
        public DbSet<Person>                   Persons                  => Set<Person>();
        public DbSet<PersonAddress>            PersonAddresses          => Set<PersonAddress>();
        public DbSet<PersonContact>            PersonContacts           => Set<PersonContact>();
        public DbSet<PersonHrProfile>          PersonHrProfiles         => Set<PersonHrProfile>();
        public DbSet<PersonEducation>          PersonEducations         => Set<PersonEducation>();
        public DbSet<PersonExperience>         PersonExperiences        => Set<PersonExperience>();
        public DbSet<PersonEmploymentHistory> PersonEmploymentHistories => Set<PersonEmploymentHistory>();
        public DbSet<PersonHrProfileReadRow>   PersonHrProfileReadRows  => Set<PersonHrProfileReadRow>();
        public DbSet<Designation>              Designations             => Set<Designation>();
        public DbSet<Designation>              JobTitles                => Set<Designation>();
        public DbSet<SalaryScale>              SalaryScales             => Set<SalaryScale>();
        public DbSet<LibraryCategory>          LibraryCategories        => Set<LibraryCategory>();
        public DbSet<LibraryType>              LibraryTypes             => Set<LibraryType>();
        public DbSet<LibraryDocument>          LibraryDocuments         => Set<LibraryDocument>();
        public DbSet<LegacyTblDocument>        LegacyTblDocuments       => Set<LegacyTblDocument>();
        public DbSet<LibraryTemplate>          LibraryTemplates         => Set<LibraryTemplate>();
        public DbSet<LibraryHardCopyLocation>  LibraryHardCopyLocations => Set<LibraryHardCopyLocation>();
        public DbSet<RoznamchaLibraryDocument> RoznamchaLibraryDocuments => Set<RoznamchaLibraryDocument>();
        public DbSet<GeneratedInvoice>         GeneratedInvoices        => Set<GeneratedInvoice>();
        public DbSet<GeneratedInvoiceLine>     GeneratedInvoiceLines    => Set<GeneratedInvoiceLine>();
        public DbSet<PayrollBenefitDefinition> PayrollBenefitDefinitions => Set<PayrollBenefitDefinition>();
        public DbSet<PayrollBenefitRule>       PayrollBenefitRules      => Set<PayrollBenefitRule>();
        public DbSet<PayrollBenefitRuleOrganization> PayrollBenefitRuleOrganizations => Set<PayrollBenefitRuleOrganization>();
        public DbSet<PayrollBenefitRuleContract> PayrollBenefitRuleContracts => Set<PayrollBenefitRuleContract>();
        public DbSet<PayrollBenefitParameter>  PayrollBenefitParameters => Set<PayrollBenefitParameter>();
        public DbSet<PayrollBonusDistribution> PayrollBonusDistributions => Set<PayrollBonusDistribution>();
        public DbSet<PayrollBonusDefinition>   PayrollBonusDefinitions => Set<PayrollBonusDefinition>();
        public DbSet<PayrollBonusRun>          PayrollBonusRuns        => Set<PayrollBonusRun>();
        public DbSet<PayrollBonusLine>         PayrollBonusLines       => Set<PayrollBonusLine>();
        public DbSet<PayrollRun>               PayrollRuns             => Set<PayrollRun>();
        public DbSet<PayrollLine>              PayrollLines            => Set<PayrollLine>();
        public DbSet<StaffPayRoll>             StaffPayRolls           => Set<StaffPayRoll>();
        public DbSet<StaffPayRollLog>          StaffPayRollLogs        => Set<StaffPayRollLog>();
        public DbSet<PayrollPeriodAdjustment>   PayrollPeriodAdjustments => Set<PayrollPeriodAdjustment>();
        public DbSet<PayrollHourlyPay>         PayrollHourlyPays       => Set<PayrollHourlyPay>();
        public DbSet<PayrollMonthlyAdjustment> PayrollMonthlyAdjustments => Set<PayrollMonthlyAdjustment>();
        public DbSet<EobiSetting>              EobiSettings            => Set<EobiSetting>();
        public DbSet<PayrollTaxSlab>           PayrollTaxSlabs         => Set<PayrollTaxSlab>();
        public DbSet<PayrollStaffTax>          PayrollStaffTaxes       => Set<PayrollStaffTax>();
        public DbSet<PayrollTaxParameter>      PayrollTaxParameters    => Set<PayrollTaxParameter>();
        public DbSet<EobiEligibility>          EobiEligibilities       => Set<EobiEligibility>();
        public DbSet<StaffMonthlyEobi>         StaffMonthlyEobis       => Set<StaffMonthlyEobi>();
        public DbSet<PayScaleRuleRegistration> PayScaleRuleRegistrations => Set<PayScaleRuleRegistration>();
        public DbSet<PayrollGridStyleRule>     PayrollGridStyleRules    => Set<PayrollGridStyleRule>();
        public DbSet<PayScaleAllowance>        PayScaleAllowances      => Set<PayScaleAllowance>();
        public DbSet<PayScaleTada>             PayScaleTadas           => Set<PayScaleTada>();
        public DbSet<PayScaleLeave>            PayScaleLeaves          => Set<PayScaleLeave>();
        public DbSet<PayRule>                  PayRules                => Set<PayRule>();
        public DbSet<SalaryPackage>             SalaryPackages          => Set<SalaryPackage>();
        public DbSet<PlatformTypeCategory>     PlatformTypeCategories   => Set<PlatformTypeCategory>();
        public DbSet<PlatformTypeValue>        PlatformTypeValues       => Set<PlatformTypeValue>();
        public DbSet<ContractType>             ContractTypes            => Set<ContractType>();
        public DbSet<FrequencyType>            FrequencyTypes           => Set<FrequencyType>();
        public DbSet<RateType>                 RateTypes                => Set<RateType>();
        public DbSet<AllowanceType>            AllowanceTypes           => Set<AllowanceType>();
        public DbSet<TadaType>                 TadaTypes                => Set<TadaType>();
        public DbSet<LeaveType>                LeaveTypes               => Set<LeaveType>();
        public DbSet<AnnouncementType>         AnnouncementTypes        => Set<AnnouncementType>();
        public DbSet<AssessmentType>           AssessmentTypes          => Set<AssessmentType>();
        public DbSet<AttendanceType>           AttendanceTypes          => Set<AttendanceType>();
        public DbSet<BenefitType>              BenefitTypes             => Set<BenefitType>();
        public DbSet<PlatformSettingAction>    PlatformSettingActions   => Set<PlatformSettingAction>();
        public DbSet<PlatformSettingProcess>   PlatformSettingProcesses => Set<PlatformSettingProcess>();
        public DbSet<PlatformSettingStatus>    PlatformSettingStatuses  => Set<PlatformSettingStatus>();
        public DbSet<PlatformSettingColor>     PlatformSettingColors    => Set<PlatformSettingColor>();
        public DbSet<PlatformSettingActionStatus> PlatformSettingActionStatuses => Set<PlatformSettingActionStatus>();
        public DbSet<PlatformSettingProcessStatus> PlatformSettingProcessStatuses => Set<PlatformSettingProcessStatus>();
        public DbSet<PlatformSettingStatusCrDbValue> PlatformSettingStatusCrDbValues => Set<PlatformSettingStatusCrDbValue>();
        public DbSet<ProcessMaster>            Processes                => Set<ProcessMaster>();
        public DbSet<ProcessApprovalCode> ProcessApprovalCodes => Set<ProcessApprovalCode>();
        public DbSet<StatusDefinition>         Statuses                 => Set<StatusDefinition>();
        public DbSet<ColorStyle>               ColorStyles              => Set<ColorStyle>();
        public DbSet<ProcessStatusStyle>       ProcessStatusStyles      => Set<ProcessStatusStyle>();
        public DbSet<StatusConfigurationManagementRow> StatusConfigurationManagementRows => Set<StatusConfigurationManagementRow>();
        public IQueryable<ProcessStatusStyle> AttendanceStatuses =>
            ProcessStatusStyles.Where(x => x.Process.ProcessName == "Attendance");
        public DbSet<AttendanceRecord>         AttendanceRecords        => Set<AttendanceRecord>();
        public DbSet<EmployeeTimingSchedule>   EmployeeTimingSchedules  => Set<EmployeeTimingSchedule>();
        public DbSet<StaffDirectoryRow>        StaffDirectoryRows       => Set<StaffDirectoryRow>();
        public DbSet<AttendanceMapRule>        AttendanceMapRules       => Set<AttendanceMapRule>();
        public DbSet<AttendanceMapRuleReadRow> AttendanceMapRuleReadRows => Set<AttendanceMapRuleReadRow>();
        public DbSet<AttendanceRuleSetting>    AttendanceRuleSettings   => Set<AttendanceRuleSetting>();
        public DbSet<WorkflowApprovalRequest> WorkflowApprovalRequests => Set<WorkflowApprovalRequest>();
        public DbSet<AttendanceRuleSettingReadRow> AttendanceRuleSettingReadRows => Set<AttendanceRuleSettingReadRow>();
        public DbSet<AttendanceDeductionRequest> AttendanceDeductionRequests => Set<AttendanceDeductionRequest>();
        public DbSet<AttendanceMonthlySettlement> AttendanceMonthlySettlements => Set<AttendanceMonthlySettlement>();
        public DbSet<AttendanceDailyFinalization> AttendanceDailyFinalizations => Set<AttendanceDailyFinalization>();
        public DbSet<AttendanceWorkMode>       AttendanceWorkModes      => Set<AttendanceWorkMode>();
        public DbSet<AttendanceDailyReportRow> AttendanceDailyReportRows => Set<AttendanceDailyReportRow>();
        public DbSet<AttendanceDeductionReportRow> AttendanceDeductionReportRows => Set<AttendanceDeductionReportRow>();
        public DbSet<ApplicationLoginSession>  ApplicationLoginSessions => Set<ApplicationLoginSession>();
        public DbSet<JwtRefreshToken>          JwtRefreshTokens         => Set<JwtRefreshToken>();
        public DbSet<AttendancePolicy> AttendancePolicies => Set<AttendancePolicy>();
        public DbSet<StaffAssessment> StaffAssessments => Set<StaffAssessment>();
        public DbSet<AssessmentBonusRule> AssessmentBonusRules => Set<AssessmentBonusRule>();
        public DbSet<AssessmentSchedule> AssessmentSchedules => Set<AssessmentSchedule>();
        public DbSet<VacancyCounter>           VacancyCounters          => Set<VacancyCounter>();
        public DbSet<Menu>                     Menus                    => Set<Menu>();
        public DbSet<MenuPermission>           MenuPermissions          => Set<MenuPermission>();
        public DbSet<Feature>                  Features                 => Set<Feature>();
        public DbSet<StaffAccessGroup>         StaffAccessGroups        => Set<StaffAccessGroup>();
        public DbSet<DepartmentAccessMatrix>   DepartmentAccessMatrix   => Set<DepartmentAccessMatrix>();
        // â”€â”€ Hierarchical RBAC (legacy â€” kept during migration) â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        public DbSet<RolePermission>           RolePermissions          => Set<RolePermission>();
        // NOTE: UserPermissionOverrides table was dropped in V2 migration.
        //       All permission writes now go through StaffMenuAccess + AccessFeatures.
        // â”€â”€ New 2-Tier RBAC â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        public DbSet<StaffMenuAccess>          StaffMenuAccesses        => Set<StaffMenuAccess>();
        public DbSet<AccessFeature>            AccessFeatures           => Set<AccessFeature>();
        public DbSet<PersonMenu>               PersonMenus              => Set<PersonMenu>();
        public DbSet<PersonFeature>            PersonFeatures           => Set<PersonFeature>();

        // â”€â”€ Multi-Tenant SaaS â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        public DbSet<Tenant>                   Tenants                  => Set<Tenant>();
        public DbSet<TenantMenuPermission>     TenantMenuPermissions    => Set<TenantMenuPermission>();
        public DbSet<TenantRolePermission>     TenantRolePermissions    => Set<TenantRolePermission>();
        public DbSet<ProcessActionAuthority>   ProcessActionAuthorities => Set<ProcessActionAuthority>();
        public DbSet<WorkflowPinPolicy> WorkflowPinPolicies => Set<WorkflowPinPolicy>();

        // â”€â”€ Communication Center â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        public DbSet<AppLookupType>     AppLookupTypes     => Set<AppLookupType>();
        public DbSet<AppLookupValue>    AppLookupValues    => Set<AppLookupValue>();
        // NOTE: AppMenuDefinitions table dropped in V2 migration. Use Menus table instead.
        public DbSet<AppNote>           AppNotes            => Set<AppNote>();
        public DbSet<AppNoteTarget>     AppNoteTargets      => Set<AppNoteTarget>();
        public DbSet<AppNoteUserStatus> AppNoteUserStatuses => Set<AppNoteUserStatus>();
        public DbSet<AppNoteUserState>  AppNoteUserStates   => Set<AppNoteUserState>();
        public DbSet<AppNoteAttachment> AppNoteAttachments  => Set<AppNoteAttachment>();
        public DbSet<ChatWorkspace> ChatWorkspaces => Set<ChatWorkspace>();
        public DbSet<ChatContactRequest> ChatContactRequests => Set<ChatContactRequest>();
        public DbSet<ChatConversation> ChatConversations => Set<ChatConversation>();
        public DbSet<ChatConversationMember> ChatConversationMembers => Set<ChatConversationMember>();
        public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
        public DbSet<ChatMessageReaction> ChatMessageReactions => Set<ChatMessageReaction>();
        public DbSet<ChatMessageDeletion> ChatMessageDeletions => Set<ChatMessageDeletion>();
        public DbSet<ChatAttachment> ChatAttachments => Set<ChatAttachment>();
        public DbSet<ChatBlock> ChatBlocks => Set<ChatBlock>();
        public DbSet<ChatRuleSetting> ChatRuleSettings => Set<ChatRuleSetting>();
        public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
        public DbSet<FaxRecipient> FaxRecipients => Set<FaxRecipient>();
        public DbSet<FaxTransmission> FaxTransmissions => Set<FaxTransmission>();
        public DbSet<FaxAttachmentMetadata> FaxAttachmentMetadata => Set<FaxAttachmentMetadata>();
        public DbSet<FaxStatusEvent> FaxStatusEvents => Set<FaxStatusEvent>();

        // ── Accounts / ROZ billing ledger ──────────────────────────────────────
        public DbSet<RoznamchaEntry> RoznamchaEntries => Set<RoznamchaEntry>();
        public DbSet<RoznamchaToAccountCategoryRow> RoznamchaToAccountCategories => Set<RoznamchaToAccountCategoryRow>();
        public DbSet<AccountsChartAccount> AccountsChartAccounts => Set<AccountsChartAccount>();
        public DbSet<AccountsCategory> AccountsCategories => Set<AccountsCategory>();
        public DbSet<AccountsCategoryType> AccountsCategoryTypes => Set<AccountsCategoryType>();
        public DbSet<AccountsRoznamchaType> AccountsRoznamchaTypes => Set<AccountsRoznamchaType>();
        public DbSet<AccountsEntryStatus> AccountsEntryStatuses => Set<AccountsEntryStatus>();
        public DbSet<AccountsTransType> AccountsTransTypes => Set<AccountsTransType>();
        public DbSet<AccountsTransMode> AccountsTransModes => Set<AccountsTransMode>();
        public DbSet<AccountsCurrency> AccountsCurrencies => Set<AccountsCurrency>();
        public DbSet<AccountsDateLabel> AccountsDateLabels => Set<AccountsDateLabel>();
        public DbSet<AccountsModuleSettings> AccountsModuleSettings => Set<AccountsModuleSettings>();
        public DbSet<BillingRoznamchaImport> BillingRoznamchaImports => Set<BillingRoznamchaImport>();
        public DbSet<BankStatement> BankStatements => Set<BankStatement>();
        public DbSet<EMarketingSalesRozEntry> EMarketingSalesRozEntries => Set<EMarketingSalesRozEntry>();
        public DbSet<SaleRoznamchaCompany> SaleRoznamchaCompanies => Set<SaleRoznamchaCompany>();
        public DbSet<SaleRoznamchaPlatform> SaleRoznamchaPlatforms => Set<SaleRoznamchaPlatform>();
        public DbSet<SaleRoznamchaProductCategory> SaleRoznamchaProductCategories => Set<SaleRoznamchaProductCategory>();
        public DbSet<SaleRoznamchaProduct> SaleRoznamchaProducts => Set<SaleRoznamchaProduct>();
        public DbSet<SaleRoznamchaInventoryPlatformBatch> SaleRoznamchaInventoryPlatformBatches => Set<SaleRoznamchaInventoryPlatformBatch>();
        public DbSet<SaleRoznamchaStockReceipt> SaleRoznamchaStockReceipts => Set<SaleRoznamchaStockReceipt>();
        public DbSet<SaleRoznamchaPurchaseImport> SaleRoznamchaPurchaseImports => Set<SaleRoznamchaPurchaseImport>();
        public DbSet<SaleRoznamchaInventoryMovement> SaleRoznamchaInventoryMovements => Set<SaleRoznamchaInventoryMovement>();
        public DbSet<SaleRoznamchaSaleStatus> SaleRoznamchaSaleStatuses => Set<SaleRoznamchaSaleStatus>();
        public DbSet<SaleRoznamchaPaidStatus> SaleRoznamchaPaidStatuses => Set<SaleRoznamchaPaidStatus>();
        public DbSet<SaleRoznamchaChargeLabel> SaleRoznamchaChargeLabels => Set<SaleRoznamchaChargeLabel>();
        public DbSet<SaleRoznamchaLocation> SaleRoznamchaLocations => Set<SaleRoznamchaLocation>();
        public DbSet<SaleRoznamchaTransactionDateLabel> SaleRoznamchaTransactionDateLabels => Set<SaleRoznamchaTransactionDateLabel>();
        public DbSet<SaleRoznamchaAmountEffect> SaleRoznamchaAmountEffects => Set<SaleRoznamchaAmountEffect>();
        public DbSet<SaleRoznamchaInvoice> SaleRoznamchaInvoices => Set<SaleRoznamchaInvoice>();
        public DbSet<SaleRoznamchaInvoiceCharge> SaleRoznamchaInvoiceCharges => Set<SaleRoznamchaInvoiceCharge>();
        public DbSet<SaleRoznamchaInvoiceTransactionDate> SaleRoznamchaInvoiceTransactionDates => Set<SaleRoznamchaInvoiceTransactionDate>();
        public DbSet<SaleRoznamchaDailySale> SaleRoznamchaDailySales => Set<SaleRoznamchaDailySale>();
        public DbSet<SaleRoznamchaDailySaleCharge> SaleRoznamchaDailySaleCharges => Set<SaleRoznamchaDailySaleCharge>();
        public DbSet<SaleRoznamchaDailySaleTransactionDate> SaleRoznamchaDailySaleTransactionDates => Set<SaleRoznamchaDailySaleTransactionDate>();
        public DbSet<SaleRoznamchaDailySaleStockAllocation> SaleRoznamchaDailySaleStockAllocations => Set<SaleRoznamchaDailySaleStockAllocation>();
        public DbSet<RoznamchaEntryProcessLog> RoznamchaEntryProcessLogs => Set<RoznamchaEntryProcessLog>();
        public DbSet<RoznamchaEntryAccess> RoznamchaEntryAccesses => Set<RoznamchaEntryAccess>();
        public DbSet<AccountsEntryDocument> AccountsEntryDocuments => Set<AccountsEntryDocument>();
        public DbSet<AccountsReportFilter> AccountsReportFilters => Set<AccountsReportFilter>();
        public DbSet<AccountsReportFilterCategory> AccountsReportFilterCategories => Set<AccountsReportFilterCategory>();
        public DbSet<AccountsReportFilterAccount> AccountsReportFilterAccounts => Set<AccountsReportFilterAccount>();
        public DbSet<AccountsReportFilterSubAccount> AccountsReportFilterSubAccounts => Set<AccountsReportFilterSubAccount>();
        public DbSet<AccountsProject> AccountsProjects => Set<AccountsProject>();
        public DbSet<AccountsProjectCostRule> AccountsProjectCostRules => Set<AccountsProjectCostRule>();
        public DbSet<AccountsTaxType> AccountsTaxTypes => Set<AccountsTaxType>();
        public DbSet<ReminderReceivable> ReminderReceivables => Set<ReminderReceivable>();
        public DbSet<ReminderPayable> ReminderPayables => Set<ReminderPayable>();
        public DbSet<AnnualReportType> AnnualReportTypes => Set<AnnualReportType>();
        public DbSet<AnnualReportFilter> AnnualReportFilters => Set<AnnualReportFilter>();
        public DbSet<AnnualReportHeader> AnnualReportHeaders => Set<AnnualReportHeader>();
        public DbSet<AnnualReportLine> AnnualReportLines => Set<AnnualReportLine>();

        // ── OCR EOB Module ────────────────────────────────────────────────────
        // New tables (created by AddOcrEobModule migration):
        public DbSet<OcrUploadedRecord>  OcrUploadedRecords  => Set<OcrUploadedRecord>();
        public DbSet<OcrDocHeader>       OcrDocHeaders       => Set<OcrDocHeader>();
        public DbSet<OcrPatientDetail>   OcrPatientDetails   => Set<OcrPatientDetail>();
        public DbSet<OcrProcedureDetail> OcrProcedureDetails => Set<OcrProcedureDetail>();
        public DbSet<OcrGrpAmtDetail>    OcrGrpAmtDetails    => Set<OcrGrpAmtDetail>();
        public DbSet<OcrProRemDetail>    OcrProRemDetails    => Set<OcrProRemDetail>();
        public DbSet<OcrTotalClaimInfo>  OcrTotalClaimInfos  => Set<OcrTotalClaimInfo>();
        public DbSet<EobGrpCodeRule>     EobGrpCodeRules     => Set<EobGrpCodeRule>();
        // View (no migration):
        public DbSet<OcrDocumentView>    OcrDocumentViews    => Set<OcrDocumentView>();

        // ── Billing Domain (existing SQL tables — NO migrations) ──────────────
        public DbSet<BillingPatient>        BillingPatients       => Set<BillingPatient>();
        public DbSet<BillingPerson>         BillingPersons        => Set<BillingPerson>();
        public DbSet<BillingAppointment>    BillingAppointments   => Set<BillingAppointment>();
        public DbSet<BillingClaim>          BillingClaims         => Set<BillingClaim>();
        public DbSet<BillingApptCodeView>   BillingApptCodeViews  => Set<BillingApptCodeView>();
        public DbSet<BillingApptCode>       BillingApptCodes      => Set<BillingApptCode>();
        public DbSet<BillingPaymentRow>     BillingPaymentRows    => Set<BillingPaymentRow>();
        public DbSet<BillingPatientAppointmentLog> BillingPatientAppointmentLogs => Set<BillingPatientAppointmentLog>();
        public DbSet<BillingClaimGroupCode> BillingClaimGroupCodes => Set<BillingClaimGroupCode>();
        public DbSet<BillingClaimEobDoc>    BillingClaimEobDocs   => Set<BillingClaimEobDoc>();
        public DbSet<BillingClaimsLog>      BillingClaimsLogs     => Set<BillingClaimsLog>();
        public DbSet<BillingCarrier>        BillingCarriers       => Set<BillingCarrier>();
        public DbSet<BillingBaseInsurance>  BillingBaseInsurances => Set<BillingBaseInsurance>();
        public DbSet<BillingPatientInsurance> BillingPatientInsurances => Set<BillingPatientInsurance>();
        public DbSet<BillingInsuranceNew>   BillingInsuranceNews  => Set<BillingInsuranceNew>();
        public DbSet<BillingProcedureCode>  BillingProcedureCodes => Set<BillingProcedureCode>();
        public DbSet<BillingDocumentProcess> BillingDocumentProcesses => Set<BillingDocumentProcess>();
        public DbSet<BillingRoznamchaStaging> BillingRoznamchas => Set<BillingRoznamchaStaging>();
        public DbSet<BillingOffice>         BillingOffices        => Set<BillingOffice>();
        public DbSet<BillingPatientType>    BillingPatientTypes   => Set<BillingPatientType>();
        public DbSet<BillingEobStatusRule>  BillingEobStatusRules => Set<BillingEobStatusRule>();
        public DbSet<BillingClaimCodeStatusLog> BillingClaimCodeStatusLogs => Set<BillingClaimCodeStatusLog>();
        public DbSet<BillingProcessCode> BillingProcessCodes => Set<BillingProcessCode>();
        public DbSet<BillingArRule> BillingArRules => Set<BillingArRule>();

        // ── Copay Module ───────────────────────────────────────────────────────
        public DbSet<CopayStatement> CopayStatements => Set<CopayStatement>();
        public DbSet<CopayImportBatch> CopayImportBatches => Set<CopayImportBatch>();
        public DbSet<CopayImportRow> CopayImportRows => Set<CopayImportRow>();
        public DbSet<CopaySettlementLink> CopaySettlementLinks => Set<CopaySettlementLink>();

        // ── Email Module ───────────────────────────────────────────────────────
        public DbSet<tblMessage> tblMessage => Set<tblMessage>();
        public DbSet<tblEmailDocuments> tblEmailDocuments => Set<tblEmailDocuments>();

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);


            // -- OCR EOB: keyless view and billing-domain tables (no migrations) --
            builder.Entity<OcrDocumentView>().ToView("vgetOcrUploadedDocsDetails").HasNoKey();
            builder.Entity<OcrUploadedRecord>().HasQueryFilter(row =>
                _tenantService != null && _tenantService.TenantId != null && row.OrgId == _tenantService.TenantId);
            builder.Entity<OcrDocHeader>().HasQueryFilter(row =>
                _tenantService != null && _tenantService.TenantId != null && row.OrgId == _tenantService.TenantId);
            builder.Entity<OcrPatientDetail>().HasQueryFilter(row =>
                _tenantService != null && _tenantService.TenantId != null && row.OrgId == _tenantService.TenantId);
            builder.Entity<OcrProcedureDetail>().HasQueryFilter(row =>
                _tenantService != null && _tenantService.TenantId != null && row.OrgId == _tenantService.TenantId);
            builder.Entity<OcrTotalClaimInfo>().HasQueryFilter(row =>
                _tenantService != null && _tenantService.TenantId != null && row.OrgId == _tenantService.TenantId);
            builder.Entity<EobGrpCodeRule>().HasQueryFilter(row =>
                _tenantService != null && _tenantService.TenantId != null && row.OrgId == _tenantService.TenantId);
            builder.Entity<OcrDocumentView>().HasQueryFilter(row =>
                _tenantService != null && _tenantService.TenantId != null && row.OrgId == _tenantService.TenantId);
            builder.Entity<OcrUploadedRecord>()
                .HasIndex(x => new { x.OrgId, x.Source, x.Check_EFT })
                .IsUnique()
                .HasFilter("[OrgId] IS NOT NULL AND [Source] IS NOT NULL AND [Check_EFT] IS NOT NULL AND [Check_EFT] <> ''");
            builder.Entity<EobGrpCodeRule>()
                .HasIndex(x => new { x.OrgId, x.Type, x.ExplanationCodeKey })
                .IsUnique()
                .HasFilter("[OrgId] IS NOT NULL AND [Type] IS NOT NULL AND [ExplanationCodeKey] IS NOT NULL");
            builder.Entity<EobGrpCodeRule>()
                .HasIndex(x => new { x.OrgId, x.GroupCode, x.Code })
                .IsUnique()
                .HasFilter("[OrgId] IS NOT NULL AND [Grp_Code] IS NOT NULL AND [Code] IS NOT NULL");
            builder.Entity<BillingApptCodeView>(e =>
            {
                e.ToView("vgetApptCodes");
                e.HasNoKey();
                e.Property(x => x.ApptCodeId).HasColumnName("Id");
                e.Property(x => x.AppointmentId).HasColumnName("ApptId");
                e.Property(x => x.ProcedureCode).HasColumnName("Codes");
                e.Property(x => x.ProcedureCodeId).HasColumnName("CodeId");
                e.Property(x => x.LineEobStatusId).HasColumnName("Eob_StatudId");
                e.Property(x => x.PolicyNo).HasColumnName("PolicyNumber");
                e.Property(x => x.PatientResponsibility).HasColumnName("Pt_R");
                e.Property(x => x.Paid).HasColumnName("Paid_Amt");
                e.Property(x => x.CoInsurance).HasColumnName("Coins_Amt");
                e.Property(x => x.Deductible).HasColumnName("Ded_Amt");
                e.Property(x => x.EobAllowed).HasColumnName("EobAllowedAmt");
                e.Property(x => x.IsUpload).HasColumnName("isUpload");
                e.Property(x => x.IsCreatedFromEobs).HasColumnName("isCreatedFromEobs");
                e.Property(x => x.PatientNo).HasColumnName("PatientNo");
                e.Property(x => x.TenantId).HasColumnName("TenantId");
                e.Property(x => x.OrgId).HasColumnName("OrgId");
                e.Property(x => x.Dos).HasColumnName("DOS");
                e.Ignore(x => x.Billed);
                e.Ignore(x => x.Allowed);
                e.Ignore(x => x.Balance);
                e.Ignore(x => x.FillSource);
                e.Ignore(x => x.Modifiers);
                e.Ignore(x => x.CreatedDate);
                e.Ignore(x => x.InsuranceCompanyId);
            });
            // Billing domain tables already exist in SQL -- exclude from migrations:
            builder.Entity<BillingPatient>().ToTable("tblPatient").HasKey(x => x.PatientId);
            builder.Entity<BillingPerson>().ToTable("tblPerson").HasKey(x => x.PersonId);
            builder.Entity<BillingAppointment>().ToTable("tblAppointment").HasKey(x => x.AppointmentId);
            builder.Entity<BillingClaim>().ToTable("tblInsPTClaims").HasKey(x => x.ClaimId);
            builder.Entity<BillingApptCode>().ToTable("tblApptCodes").HasKey(x => x.ApptCodeId);
            builder.Entity<BillingPaymentRow>().ToTable("tblClaimCodeAmountDetails").HasKey(x => x.Id);
            builder.Entity<BillingPatientAppointmentLog>().ToTable("tblPatientApptLog").HasKey(x => x.Id);
            builder.Entity<BillingClaimGroupCode>(entity =>
            {
                entity.ToTable("tblClaimGrpCodeDetails");
                entity.HasKey(x => x.Id);
                entity.HasIndex(x => new { x.TenantId, x.AppClaimId, x.AppCodeId, x.CodeAmtId, x.GroupCode });
            });
            builder.Entity<BillingClaimEobDoc>().ToTable("tblClaimEobDocuments").HasKey(x => x.Id);
            builder.Entity<BillingClaimsLog>().ToTable("tblClaimsLog").HasKey(x => x.Id);
            builder.Entity<BillingCarrier>().ToTable("tblCarrier").HasKey(x => x.CarrierId);
            builder.Entity<BillingBaseInsurance>().ToTable("tblBaseDetailsOfInsurance").HasKey(x => x.Id);
            builder.Entity<BillingPatientInsurance>().ToTable("tblPatientInsurance").HasKey(x => x.Id);
            builder.Entity<BillingInsuranceNew>().ToTable("tblInsuranceNew").HasKey(x => x.Id);
            builder.Entity<BillingProcedureCode>().ToTable("tblProcedureCodes").HasKey(x => x.ProcCodeId);
            builder.Entity<BillingDocumentProcess>().ToTable("tblDocumentsProcess").HasKey(x => x.Id);
            builder.Entity<BillingRoznamchaStaging>().ToTable("tblBillingRoznamcha").HasKey(x => x.Id);
            builder.Entity<BillingOffice>().ToTable("tblOffices").HasKey(x => x.OfficeId);
            builder.Entity<BillingPatientType>().ToTable("tblPatientType").HasKey(x => x.PtTypeId);
            builder.Entity<BillingEobStatusRule>().ToTable("tblEobStatusNeglectRule").HasKey(x => x.Id);
            builder.Entity<BillingClaimCodeStatusLog>().ToTable("tblClaimCodeStatusLog").HasKey(x => x.Id);
            builder.Entity<BillingProcessCode>().ToTable("tblProcessCode").HasKey(x => x.Id);
            builder.Entity<BillingArRule>().ToTable("tblBillingARRules").HasKey(x => x.Id);
            builder.Entity<FaxRecipient>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<FaxTransmission>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<FaxAttachmentMetadata>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<FaxStatusEvent>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<FaxRecipient>().HasIndex(x => new { x.TenantId, x.NormalizedFaxNumber }).IsUnique();
            builder.Entity<FaxTransmission>().HasIndex(x => new { x.TenantId, x.IdempotencyKey }).IsUnique();
            builder.Entity<FaxTransmission>().HasIndex(x => new { x.Provider, x.ProviderFaxId }).IsUnique().HasFilter("[ProviderFaxId] IS NOT NULL");
            builder.Entity<FaxStatusEvent>().HasIndex(x => new { x.TenantId, x.ProviderEventReference }).IsUnique().HasFilter("[ProviderEventReference] IS NOT NULL");
            builder.Entity<CopayStatement>(entity =>
            {
                entity.HasQueryFilter(row =>
                    _tenantService != null && !_tenantService.IsSuperAdmin &&
                    _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
                entity.HasIndex(x => new { x.TenantId, x.PaymentDate });
                entity.HasIndex(x => x.AcctId);
                entity.HasIndex(x => new { x.TenantId, x.IsSettled, x.StatusId });
                entity.HasIndex(x => new { x.TenantId, x.Ref })
                    .IsUnique()
                    .HasFilter("[Ref] IS NOT NULL");
                entity.HasIndex(x => new { x.TenantId, x.MatchedRoznamchaEntryId });
                entity.HasIndex(x => new { x.TenantId, x.LegacyId })
                    .IsUnique()
                    .HasFilter("[LegacyId] IS NOT NULL");
                entity.HasIndex(x => new { x.TenantId, x.SourceFingerprint });
                entity.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.AcctId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<RoznamchaEntry>().WithMany().HasForeignKey(x => x.MatchedRoznamchaEntryId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<CopayImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<CopayImportBatch>(entity =>
            {
                entity.HasQueryFilter(row =>
                    _tenantService != null && !_tenantService.IsSuperAdmin &&
                    _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
                entity.HasIndex(x => new { x.TenantId, x.FileHash, x.Stage }).IsUnique();
                entity.HasIndex(x => new { x.TenantId, x.CreatedOnUtc });
                entity.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<CopayImportRow>(entity =>
            {
                entity.HasQueryFilter(row =>
                    _tenantService != null && !_tenantService.IsSuperAdmin &&
                    _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
                entity.HasIndex(x => new { x.TenantId, x.ImportBatchId, x.SourceRowNumber }).IsUnique();
                entity.HasIndex(x => new { x.TenantId, x.Fingerprint });
                entity.HasOne<CopayImportBatch>().WithMany().HasForeignKey(x => x.ImportBatchId).OnDelete(DeleteBehavior.Cascade);
                // Bind the declared navigation properties explicitly.  Using the
                // navigation-less HasOne<T>() overload here makes EF discover the
                // navigations as separate relationships and creates shadow FKs
                // named RoznamchaEntryId1/CopayStatementId1.  Those columns are not
                // (and must not be) part of the normalized import schema.
                entity.HasOne(x => x.RoznamchaEntry)
                    .WithMany()
                    .HasForeignKey(x => x.RoznamchaEntryId)
                    .OnDelete(DeleteBehavior.Restrict);
                entity.HasOne(x => x.CopayStatement)
                    .WithMany()
                    .HasForeignKey(x => x.CopayStatementId)
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<CopaySettlementLink>(entity =>
            {
                entity.HasQueryFilter(row =>
                    _tenantService != null && !_tenantService.IsSuperAdmin &&
                    _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
                entity.HasIndex(x => new { x.TenantId, x.SourceRoznamchaEntryId, x.IsActive });
                entity.HasIndex(x => new { x.TenantId, x.SourceCopayStatementId, x.IsActive });
                entity.HasIndex(x => new { x.TenantId, x.TargetRoznamchaEntryId, x.IsActive });
                entity.HasIndex(x => new { x.TenantId, x.TargetCopayStatementId, x.IsActive });
                entity.HasIndex(x => new { x.TenantId, x.TargetBankStatementId, x.IsActive });
                entity.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<RoznamchaEntry>().WithMany().HasForeignKey(x => x.SourceRoznamchaEntryId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<CopayStatement>().WithMany().HasForeignKey(x => x.SourceCopayStatementId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<RoznamchaEntry>().WithMany().HasForeignKey(x => x.TargetRoznamchaEntryId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<CopayStatement>().WithMany().HasForeignKey(x => x.TargetCopayStatementId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<BankStatement>().WithMany().HasForeignKey(x => x.TargetBankStatementId).OnDelete(DeleteBehavior.Restrict);
                entity.HasOne<PlatformSettingStatus>().WithMany().HasForeignKey(x => x.StatusId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<FaxTransmission>().HasOne(x => x.Recipient).WithMany().HasForeignKey(x => x.RecipientId).OnDelete(DeleteBehavior.Restrict);
            builder.Entity<FaxAttachmentMetadata>().HasOne(x => x.Transmission).WithMany(x => x.Attachments).HasForeignKey(x => x.TransmissionId).OnDelete(DeleteBehavior.Cascade);
            builder.Entity<FaxStatusEvent>().HasOne(x => x.Transmission).WithMany(x => x.Events).HasForeignKey(x => x.TransmissionId).OnDelete(DeleteBehavior.Cascade);

            // Global filters are fail-closed. A request without a verified tenant
            // sees no operational rows, and SuperAdmin sees no tenant operational
            // rows. Explicit IgnoreQueryFilters is reserved for reviewed platform
            // provisioning services.
            builder.Entity<ChatWorkspace>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ChatContactRequest>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ChatConversation>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ChatConversationMember>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ChatMessage>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ChatMessageReaction>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ChatMessageDeletion>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ChatAttachment>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ChatBlock>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ChatRuleSetting>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<Person>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PersonAddress>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Person != null &&
                row.Person.TenantId == _tenantService.TenantId);
            builder.Entity<PersonContact>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Person != null &&
                row.Person.TenantId == _tenantService.TenantId);
            builder.Entity<PersonHrProfile>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PersonEducation>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PersonExperience>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PersonHrProfileReadRow>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<Vacancy>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<StaffVacancy>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<StaffDirectoryRow>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<StaffAccessGroup>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Staff != null &&
                row.Staff.TenantId == _tenantService.TenantId);
            builder.Entity<DepartmentAccessMatrix>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Staff != null &&
                row.Staff.TenantId == _tenantService.TenantId);
            builder.Entity<StaffMenuAccess>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Staff != null &&
                row.Staff.TenantId == _tenantService.TenantId);
            builder.Entity<UserPermissionOverride>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Staff != null &&
                row.Staff.TenantId == _tenantService.TenantId);
            builder.Entity<PersonMenu>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Person != null &&
                row.Person.TenantId == _tenantService.TenantId);
            builder.Entity<PersonFeature>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Person != null &&
                row.Person.TenantId == _tenantService.TenantId);
            builder.Entity<Designation>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SalaryScale>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollBenefitDefinition>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollBenefitRule>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollBenefitRuleOrganization>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollBenefitRuleContract>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollBenefitParameter>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollBonusDefinition>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollBonusRun>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollBonusLine>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollRun>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollLine>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<StaffPayRoll>(e =>
            {
                e.ToTable("tblStaffPayRoll");
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.HasIndex(x => new { x.TenantId, x.SalMonth, x.Year, x.LTNO }).IsUnique().HasFilter("[LTNO] IS NOT NULL");
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<StaffPayRoll>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<StaffPayRollLog>(e =>
            {
                e.ToTable("tblStaffPayRollLogs");
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.OldValuesJson).HasColumnType("nvarchar(max)");
                e.Property(x => x.NewValuesJson).HasColumnType("nvarchar(max)");
                e.HasIndex(x => new { x.TenantId, x.PayrollRunId, x.ChangedOnUtc });
                e.HasIndex(x => new { x.TenantId, x.StaffPayRollId, x.ChangedOnUtc });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<PayrollRun>().WithMany().HasForeignKey(x => x.PayrollRunId).OnDelete(DeleteBehavior.SetNull);
            });
            builder.Entity<StaffPayRollLog>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollPeriodAdjustment>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollHourlyPay>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollMonthlyAdjustment>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<EobiSetting>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollTaxSlab>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollStaffTax>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollTaxParameter>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<EobiEligibility>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<StaffMonthlyEobi>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayScaleRuleRegistration>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayrollGridStyleRule>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayScaleAllowance>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayScaleTada>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayScaleLeave>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PayRule>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SalaryPackage>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin && _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<LibraryDocument>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<LibraryTemplate>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<LibraryHardCopyLocation>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<RoznamchaLibraryDocument>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<GeneratedInvoice>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<GeneratedInvoiceLine>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Invoice != null &&
                row.Invoice.TenantId == _tenantService.TenantId);
            builder.Entity<RoznamchaEntry>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<RoznamchaToAccountCategoryRow>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AccountsChartAccount>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AccountsCategory>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AccountsEntryStatus>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null &&
                (row.TenantId == null || row.TenantId == _tenantService.TenantId));
            builder.Entity<AccountsModuleSettings>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<BillingRoznamchaImport>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<BankStatement>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<EMarketingSalesRozEntry>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaCompany>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaPlatform>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaProductCategory>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaProduct>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaStockReceipt>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaPurchaseImport>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaInventoryMovement>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaSaleStatus>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaPaidStatus>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaChargeLabel>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaLocation>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaTransactionDateLabel>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaAmountEffect>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaInvoice>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaInvoiceCharge>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaInvoiceTransactionDate>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaDailySale>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaDailySaleCharge>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaDailySaleTransactionDate>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<SaleRoznamchaDailySaleStockAllocation>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<RoznamchaEntryProcessLog>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<RoznamchaEntryAccess>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AccountsEntryDocument>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AccountsReportFilter>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AccountsProject>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AccountsProjectCostRule>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AccountsTaxType>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null &&
                (row.TenantId == null || row.TenantId == _tenantService.TenantId));
            builder.Entity<ReminderReceivable>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ReminderPayable>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AnnualReportFilter>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AnnualReportHeader>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PlatformTypeValue>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<PlatformTypeTableRow>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AttendanceRecord>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AttendanceDeductionRequest>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AttendanceMonthlySettlement>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AttendanceDailyFinalization>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<ApplicationLoginSession>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<EmployeeTimingSchedule>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AttendanceMapRule>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AttendanceMapRuleReadRow>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AttendanceRuleSetting>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<WorkflowApprovalRequest>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AttendanceRuleSettingReadRow>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AppNote>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null &&
                (row.TenantId == null || row.TenantId == _tenantService.TenantId));
            builder.Entity<AppNoteTarget>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Note != null &&
                (row.Note.TenantId == null || row.Note.TenantId == _tenantService.TenantId));
            builder.Entity<AppNoteUserStatus>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Note != null &&
                (row.Note.TenantId == null || row.Note.TenantId == _tenantService.TenantId));
            builder.Entity<AppNoteUserState>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Note != null &&
                (row.Note.TenantId == null || row.Note.TenantId == _tenantService.TenantId));
            builder.Entity<AppNoteAttachment>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.Note != null &&
                (row.Note.TenantId == null || row.Note.TenantId == _tenantService.TenantId));
            builder.Entity<StaffAssessment>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AssessmentBonusRule>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
            builder.Entity<AssessmentSchedule>().HasQueryFilter(row =>
                _tenantService != null && !_tenantService.IsSuperAdmin &&
                _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);

            // ——— ApplicationUser (AspNetUsers) — multi-tenant columns ————————————
            builder.Entity<ApplicationUser>(e =>
            {
                e.Property(u => u.TenantId).IsRequired(false);
                e.Property(u => u.IsSuperAdmin).HasDefaultValue(false);
                e.Property(u => u.IsTenantAdmin).HasDefaultValue(false);
                e.HasIndex(u => u.TenantId);
            });

            builder.Entity<JwtRefreshToken>(e =>
            {
                e.ToTable("JwtRefreshTokens");
                e.HasKey(x => x.Id);
                e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
                e.Property(x => x.UserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.CreatedByIp).HasMaxLength(45);
                e.Property(x => x.RevokedByIp).HasMaxLength(45);
                e.Property(x => x.UserAgent).HasMaxLength(300);
                e.Property(x => x.ReplacedByTokenHash).HasMaxLength(64);
                e.Property(x => x.RevocationReason).HasMaxLength(100);
                e.HasIndex(x => x.TokenHash).IsUnique();
                e.HasIndex(x => new { x.UserId, x.ExpiresOnUtc, x.RevokedOnUtc });
                e.HasOne(x => x.User)
                    .WithMany()
                    .HasForeignKey(x => x.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // ——— Tenants table ——————————————————————————————————————————————————
            builder.Entity<ApplicationLoginSession>(e =>
            {
                e.ToTable("ApplicationLoginSessions");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.IdentityUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.IpAddress).HasMaxLength(45).IsRequired(false);
                e.Property(x => x.UserAgent).HasMaxLength(300).IsRequired(false);
                e.Property(x => x.Source).HasMaxLength(50).HasDefaultValue("Software");
                e.Property(x => x.Remarks).HasMaxLength(500).IsRequired(false);
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.Property(x => x.WorkingMinutes).HasDefaultValue(0);
                e.HasIndex(x => new { x.TenantId, x.SessionDate });
                e.HasIndex(x => new { x.IdentityUserId, x.LogoutUtc });
                e.HasIndex(x => new { x.StaffId, x.SessionDate });
                e.HasOne(x => x.Staff)
                 .WithMany()
                 .HasForeignKey(x => x.StaffId)
                 .OnDelete(DeleteBehavior.SetNull)
                 .IsRequired(false);
                e.HasOne(x => x.Person)
                 .WithMany()
                 .HasForeignKey(x => x.PersonId)
                 .OnDelete(DeleteBehavior.SetNull)
                 .IsRequired(false);
                e.HasOne(x => x.IdentityUser)
                 .WithMany()
                 .HasForeignKey(x => x.IdentityUserId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<Tenant>(e =>
            {
                e.ToTable("Tenants");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.TenantName).HasMaxLength(150).IsRequired();
                e.Property(x => x.TenantCode).HasMaxLength(20).IsRequired();
                e.HasIndex(x => x.LegacyOrganizationId)
                    .IsUnique()
                    .HasFilter("[LegacyOrganizationId] IS NOT NULL");
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired(false);
                e.Property(x => x.BrandingFileName).HasMaxLength(255).IsRequired(false);
                e.Property(x => x.BrandingContentType).HasMaxLength(100).IsRequired(false);
                e.Property(x => x.BrandingAssetType).HasMaxLength(20).IsRequired(false);
                e.Property(x => x.BrandingContent).HasColumnType("varbinary(max)").IsRequired(false);
                e.Property(x => x.BrandingUpdatedOnUtc).IsRequired(false);

                // One org node = one tenant
                e.HasIndex(x => x.OrganizationTreeId).IsUnique();
                e.HasIndex(x => x.TenantCode).IsUnique();

                e.HasOne(x => x.OrganizationNode)
                 .WithMany()
                 .HasForeignKey(x => x.OrganizationTreeId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            // ——— TenantMenuPermissions ——————————————————————————————————————————
            builder.Entity<TenantMenuPermission>(e =>
            {
                e.ToTable("TenantMenuPermissions");
                e.HasKey(x => new { x.TenantId, x.MenuId });
                e.Property(x => x.IsAllow).HasDefaultValue(true);
                // Do NOT configure store defaults for CRUD flags. EF Core skips
                // INSERT columns when the value equals HasDefaultValue(...), and
                // a mismatched SQL default previously turned full CRUD into View-only.
                e.Property(x => x.CanView).IsRequired();
                e.Property(x => x.CanAdd).IsRequired();
                e.Property(x => x.CanEdit).IsRequired();
                e.Property(x => x.CanDelete).IsRequired();
                e.Property(x => x.GrantedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.Property(x => x.GrantedByUserId).HasMaxLength(450).IsRequired(false);

                e.HasOne(x => x.Tenant)
                 .WithMany(t => t.MenuPermissions)
                 .HasForeignKey(x => x.TenantId)
                 .OnDelete(DeleteBehavior.Cascade);

                e.HasOne(x => x.Menu)
                 .WithMany()
                 .HasForeignKey(x => x.MenuId)
                 .OnDelete(DeleteBehavior.Cascade);

                e.HasIndex(x => x.TenantId);
                e.HasIndex(x => x.MenuId);
            });

            // ——— TenantRolePermissions ——————————————————————————————————————————
            builder.Entity<TenantRolePermission>(e =>
            {
                e.ToTable("TenantRolePermissions");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.JobTitle).HasMaxLength(100).IsRequired();
                e.Property(x => x.IsAllowed).HasDefaultValue(false);
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.Property(x => x.SetByUserId).HasMaxLength(450).IsRequired(false);

                // Unique: one row per (TenantId + JobTitle + DeptId + PermissionId)
                e.HasIndex(x => new { x.TenantId, x.JobTitle, x.DeptId, x.PermissionId }).IsUnique();
                e.HasIndex(x => x.TenantId);
                e.HasIndex(x => new { x.TenantId, x.JobTitle });

                e.HasOne(x => x.Tenant)
                 .WithMany()
                 .HasForeignKey(x => x.TenantId)
                 .OnDelete(DeleteBehavior.Cascade);

                e.HasOne(x => x.Feature)
                 .WithMany()
                 .HasForeignKey(x => x.PermissionId)
                 .OnDelete(DeleteBehavior.Cascade);

                e.HasOne(x => x.Department)
                 .WithMany()
                 .HasForeignKey(x => x.DeptId)
                 .OnDelete(DeleteBehavior.Restrict)
                 .IsRequired(false);
            });

            // ——— Person: TenantId FK ————————————————————————————————————————————
            builder.Entity<PersonEmploymentHistory>(e =>
            {
                e.HasQueryFilter(row => _tenantService != null && !_tenantService.IsSuperAdmin &&
                    _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.PersonId, x.EndingDateUtc });
                e.HasIndex(x => new { x.TenantId, x.EmploymentStatus, x.EndingDateUtc });
                e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<Person>(e =>
            {
                e.Property(x => x.TenantId).IsRequired();
                e.HasIndex(x => x.TenantId);
                e.HasOne<Tenant>()
                 .WithMany()
                 .HasForeignKey(x => x.TenantId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            // ——— Vacancy: TenantId FK ———————————————————————————————————————————
            builder.Entity<Vacancy>(e =>
            {
                e.Property(x => x.TenantId).IsRequired();
                e.HasIndex(x => x.TenantId);
                e.HasOne<Tenant>()
                 .WithMany()
                 .HasForeignKey(x => x.TenantId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            // ——— StaffVacancy: TenantId FK ——————————————————————————————————————
            builder.Entity<StaffVacancy>(e =>
            {
                e.Property(x => x.TenantId).IsRequired();
                e.HasIndex(x => x.TenantId);
                e.HasOne<Tenant>()
                 .WithMany()
                 .HasForeignKey(x => x.TenantId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<SalaryScale>(e =>
            {
                e.ToTable("SalaryScales");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.TenantId).IsRequired();
                e.Property(x => x.ScaleName).HasMaxLength(100).IsRequired();
                e.Property(x => x.DisplayOrder).HasDefaultValue(0);
                e.Property(x => x.ScaleType).HasMaxLength(50).HasDefaultValue("Regular");
                e.Property(x => x.PayMode).HasMaxLength(20).HasDefaultValue("PM");
                e.Property(x => x.FrequencyType).HasMaxLength(50).HasDefaultValue("Regular");
                e.Property(x => x.ContractType).HasMaxLength(50);
                e.Property(x => x.RateType).HasMaxLength(20).HasDefaultValue("PM");
                e.Property(x => x.BasicSalary).HasColumnType("decimal(18,2)");
                e.Property(x => x.MaximumSalary).HasColumnType("decimal(18,2)");
                e.Property(x => x.YearlyIncrement).HasColumnType("decimal(18,2)");
                e.Property(x => x.GrossSalary).HasColumnType("decimal(18,2)");
                e.Property(x => x.CurrentPay).HasColumnType("decimal(18,2)");
                e.Property(x => x.ApplicableType).HasMaxLength(50);
                e.Property(x => x.IncrementMonths).HasMaxLength(100);
                e.HasOne(x => x.RuleRegistration).WithMany().HasForeignKey(x => x.RuleRegistrationId).OnDelete(DeleteBehavior.Restrict);
                e.Property(x => x.MedicalAllowance).HasColumnType("decimal(18,2)");
                e.Property(x => x.TravellingAllowance).HasColumnType("decimal(18,2)");
                e.Property(x => x.Other).HasColumnType("decimal(18,2)");
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => x.TenantId);
                e.HasIndex(x => new { x.TenantId, x.ScaleName }).IsUnique();
                e.HasOne<Tenant>()
                 .WithMany()
                 .HasForeignKey(x => x.TenantId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<AttendanceMonthlySettlement>(e =>
            {
                e.ToTable("AttendanceMonthlySettlements");
                e.HasKey(x => x.Id);
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.SettlementYear, x.SettlementMonth }).IsUnique();
                e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
            });

            // ——— AppNote: optional TenantId FK ——————————————————————————————————
            builder.Entity<AppNote>(e =>
            {
                e.Property(x => x.TenantId).IsRequired(false);
                e.HasIndex(x => x.TenantId);
                e.HasOne(x => x.Tenant)
                 .WithMany()
                 .HasForeignKey(x => x.TenantId)
                 .OnDelete(DeleteBehavior.Restrict)
                 .IsRequired(false);
            });

            // ——— Menu and MenuPermissions ———————————————————————————————————————
            builder.Entity<Menu>()
                .HasOne(m => m.Parent)
                .WithMany(m => m.Children)
                .HasForeignKey(m => m.ParentId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<MenuPermission>(e =>
            {
                e.ToTable("MenuPermissions");
                e.HasKey(x => new { x.MenuId, x.PermissionId });

                e.HasOne(x => x.Menu)
                 .WithMany(m => m.MenuPermissions)
                 .HasForeignKey(x => x.MenuId)
                 .OnDelete(DeleteBehavior.Cascade);

                e.HasOne(x => x.Feature)
                 .WithMany()
                 .HasForeignKey(x => x.PermissionId)
                 .OnDelete(DeleteBehavior.Cascade);

                // Optimized indexes
                e.HasIndex(x => x.MenuId);
                e.HasIndex(x => x.PermissionId);
            });

            builder.Entity<OrganizationTree>(e =>
            {
                e.ToTable("OrganizationTree", "dbo");
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedNever();
                e.Property(x => x.FlagUrl).HasMaxLength(500).IsRequired(false);
                e.HasOne(x => x.Parent)
                 .WithMany(x => x.Children)
                 .HasForeignKey(x => x.ParentId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<Vacancy>(e =>
            {
                e.ToTable("Vacancies");
                e.HasKey(x => x.VacancyId);
                e.HasIndex(x => new { x.TenantId, x.LegacyVacancyId }).IsUnique().HasFilter("[LegacyVacancyId] IS NOT NULL");
                e.Property(x => x.VacancyId).HasDefaultValueSql("NEWID()").ValueGeneratedNever();
                e.Property(x => x.IsFilled).HasDefaultValue(false);
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");

                e.HasOne(x => x.Organization)
                 .WithMany()
                 .HasForeignKey(x => x.OrganizationId)
                 .OnDelete(DeleteBehavior.Restrict);

                e.HasOne(x => x.Staff)
                 .WithOne(x => x.Vacancy)
                 .HasForeignKey<StaffVacancy>(x => x.VacancyId)
                 .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<StaffVacancy>(e =>
            {
                e.ToTable("StaffVacancy");
                e.HasKey(x => x.StaffId);
                e.HasIndex(x => new { x.TenantId, x.LegacyStaffId }).IsUnique().HasFilter("[LegacyStaffId] IS NOT NULL");
                e.Property(x => x.StaffId).HasDefaultValueSql("NEWID()").ValueGeneratedNever();

                e.HasIndex(x => x.VacancyId).IsUnique();
                e.HasIndex(x => x.PersonId).IsUnique();
                e.HasIndex(x => x.LoginId).IsUnique();

                e.HasOne(x => x.Person)
                 .WithOne(x => x.Staff)
                 .HasForeignKey<StaffVacancy>(x => x.PersonId)
                 .OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<Person>(e =>
            {
                e.ToTable("Persons");
                e.HasKey(x => x.PersonId);
                e.HasIndex(x => new { x.TenantId, x.LegacyPersonId }).IsUnique().HasFilter("[LegacyPersonId] IS NOT NULL");
                e.Property(x => x.PersonId).HasDefaultValueSql("NEWID()").ValueGeneratedNever();
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.Property(x => x.IdentityUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.ProfilePhotoUrl).HasMaxLength(500).IsRequired(false);
                e.Property(x => x.PersonalEmail).HasMaxLength(256).IsRequired(false);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.ShiftStartTime).HasDefaultValue("09:00");
                e.Property(x => x.ShiftEndTime).HasDefaultValue("18:00");
                e.Property(x => x.TimeZoneId).HasDefaultValue("Asia/Karachi");

                e.HasIndex(x => x.IdentityUserId).IsUnique();
                e.HasIndex(x => x.ReportsToPersonId);
                e.HasOne(x => x.ReportsToPerson)
                 .WithMany(x => x.DirectReports)
                 .HasForeignKey(x => x.ReportsToPersonId)
                 .OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(x => x.AlternativeReportsToPersonId);
                e.HasOne(x => x.AlternativeReportsToPerson)
                 .WithMany(x => x.AlternativeDirectReports)
                 .HasForeignKey(x => x.AlternativeReportsToPersonId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<PersonAddress>(e =>
            {
                e.ToTable("PersonAddresses");
                e.HasKey(x => x.AddressId);
                e.Property(x => x.AddressId).HasDefaultValueSql("NEWID()").ValueGeneratedNever();
                e.Property(x => x.AddressType).HasMaxLength(20).IsRequired();

                e.HasIndex(x => new { x.PersonId, x.AddressType }).IsUnique();

                e.HasOne(x => x.Person)
                 .WithMany(x => x.Addresses)
                 .HasForeignKey(x => x.PersonId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ProcessMaster>(e =>
            {
                e.ToTable("Processes");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.ProcessName).HasMaxLength(100).IsRequired();
                e.HasIndex(x => x.ProcessName).IsUnique();
            });

            builder.Entity<StatusDefinition>(e =>
            {
                e.ToTable("Statuses");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.StatusName).HasMaxLength(100).IsRequired();
                e.HasIndex(x => x.StatusName).IsUnique();
            });

            builder.Entity<ColorStyle>(e =>
            {
                e.ToTable("ColorStyles");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.ColorName).HasMaxLength(100).IsRequired();
                e.Property(x => x.ColorCode).HasMaxLength(20);
                e.Property(x => x.FontColor).HasMaxLength(20);
                e.Property(x => x.FontSize).HasMaxLength(20);
                e.HasIndex(x => new { x.ColorName, x.ColorCode, x.FontColor, x.FontSize }).IsUnique();
            });

            builder.Entity<ProcessStatusStyle>(e =>
            {
                e.ToTable("ProcessStatusStyles");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.Code).HasMaxLength(10).IsRequired();
                e.Property(x => x.Description).HasMaxLength(500);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.ProcessId, x.Code }).IsUnique().HasFilter("[TenantId] IS NULL");
                e.HasIndex(x => new { x.TenantId, x.ProcessId, x.Code }).IsUnique().HasFilter("[TenantId] IS NOT NULL");
                e.HasIndex(x => new { x.ProcessId, x.StatusId, x.ColorStyleId }).HasFilter("[TenantId] IS NULL");
                e.HasOne(x => x.Process).WithMany(x => x.StatusStyles).HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Status).WithMany(x => x.ProcessStyles).HasForeignKey(x => x.StatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.ColorStyle).WithMany(x => x.ProcessStatuses).HasForeignKey(x => x.ColorStyleId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<RoznamchaToAccountCategoryRow>(e =>
            {
                e.HasNoKey();
                e.ToView("vw_RoznamchaToAccountCategory", "dbo");
                e.Property(x => x.ToCategoryName).HasMaxLength(120);
                e.Property(x => x.ToCategoryCode).HasMaxLength(40);
                e.Property(x => x.ToAccountName).HasMaxLength(200);
                e.Property(x => x.ToAccountNumber).HasMaxLength(50);
                e.Property(x => x.ToAccountCode).HasMaxLength(80);
            });

            builder.Entity<StatusConfigurationManagementRow>(e =>
            {
                e.HasNoKey();
                e.ToView("vw_StatusConfigurationsForManagement", "dbo");
                e.Property(x => x.ProcessName).HasMaxLength(100);
                e.Property(x => x.StatusName).HasMaxLength(100);
                e.Property(x => x.Code).HasMaxLength(10);
                e.Property(x => x.Description).HasMaxLength(500);
                e.Property(x => x.ColorName).HasMaxLength(100);
                e.Property(x => x.ColorCode).HasMaxLength(20);
                e.Property(x => x.FontColor).HasMaxLength(20);
                e.Property(x => x.FontSize).HasMaxLength(20);
            });

            builder.Entity<PlatformTypeCategory>(e =>
            {
                e.ToTable("PlatformTypeCategories");
                e.HasKey(x => x.Id);
                e.Property(x => x.Code).HasMaxLength(50).IsRequired();
                e.Property(x => x.Name).HasMaxLength(100).IsRequired();
                e.Property(x => x.Icon).HasMaxLength(50).IsRequired();
                e.HasIndex(x => x.Code).IsUnique();
            });

            builder.Entity<PlatformTypeValue>(e =>
            {
                e.ToTable("PlatformTypeValues");
                e.HasKey(x => x.Id);
                e.Property(x => x.Name).HasMaxLength(150).IsRequired();
                e.Property(x => x.Code).HasMaxLength(100).IsRequired();
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.TenantId, x.CategoryId, x.Code }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.CategoryId, x.DisplayOrder });
                e.HasOne(x => x.Category).WithMany(x => x.Values).HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<PlatformTypeTableRow>(e =>
            {
                e.UseTpcMappingStrategy();
                e.HasKey(x => x.Id);
                e.Property(x => x.Name).HasMaxLength(150).IsRequired();
                e.Property(x => x.Code).HasMaxLength(100).IsRequired();
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });

            ConfigurePlatformTypeTable<ContractType>(builder, "ContractTypes");
            ConfigurePlatformTypeTable<FrequencyType>(builder, "FrequencyTypes");
            ConfigurePlatformTypeTable<RateType>(builder, "RateTypes");
            ConfigurePlatformTypeTable<AllowanceType>(builder, "AllowanceTypes");
            builder.Entity<AllowanceType>(e =>
            {
                e.Property(x => x.AllowanceCategory).HasMaxLength(20).HasDefaultValue("GENERAL").IsRequired();
                e.HasIndex(x => new { x.TenantId, x.AllowanceCategory, x.DisplayOrder });
            });
            ConfigurePlatformTypeTable<TadaType>(builder, "TadaTypes");
            ConfigurePlatformTypeTable<LeaveType>(builder, "LeaveTypes");
            ConfigurePlatformTypeTable<AnnouncementType>(builder, "AnnouncementTypes");
            ConfigurePlatformTypeTable<AssessmentType>(builder, "AssessmentTypes");
            ConfigurePlatformTypeTable<AttendanceType>(builder, "AttendanceTypes");
            ConfigurePlatformTypeTable<BenefitType>(builder, "BenefitTypes");

            builder.Entity<PlatformSettingNamedRow>(e =>
            {
                e.UseTpcMappingStrategy();
                e.HasKey(x => x.Id);
                e.Property(x => x.Name).HasMaxLength(150).IsRequired();
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
            });
            ConfigurePlatformSettingNameTable<PlatformSettingAction>(builder, "Actions");
            ConfigurePlatformSettingNameTable<PlatformSettingProcess>(builder, "Processes");
            ConfigurePlatformSettingNameTable<PlatformSettingStatus>(builder, "Statuses");

            builder.Entity<PlatformSettingColor>(e =>
            {
                e.ToTable("Colors", "PlatformSettings");
                e.HasKey(x => x.Id);
                e.Property(x => x.ColorCode).HasMaxLength(9).IsRequired();
                e.Property(x => x.FontColor).HasMaxLength(9);
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => x.ColorCode).IsUnique();
            });

            builder.Entity<PlatformSettingActionStatus>(e =>
            {
                e.ToTable("ActionStatuses", "PlatformSettings");
                e.HasKey(x => x.Id);
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.ActionId, x.StatusId }).IsUnique();
                e.HasOne(x => x.Action).WithMany().HasForeignKey(x => x.ActionId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Status).WithMany().HasForeignKey(x => x.StatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Color).WithMany().HasForeignKey(x => x.ColorId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<PlatformSettingProcessStatus>(e =>
            {
                e.ToTable("ProcessStatuses", "PlatformSettings");
                e.HasKey(x => x.Id);
                e.Property(x => x.Value).HasMaxLength(150);
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.ProcessId, x.StatusId }).IsUnique();
                e.HasOne(x => x.Process).WithMany().HasForeignKey(x => x.ProcessId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Status).WithMany().HasForeignKey(x => x.StatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Color).WithMany().HasForeignKey(x => x.ColorId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<PlatformSettingStatusCrDbValue>(e =>
            {
                e.ToTable("StatusCrDbValues", "PlatformSettings");
                e.HasKey(x => x.Id);
                e.Property(x => x.CrValue).HasMaxLength(150).IsRequired();
                e.Property(x => x.DbValue).HasMaxLength(150).IsRequired();
                e.Property(x => x.CreatedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => x.StatusId).IsUnique();
                e.HasOne(x => x.Status).WithMany().HasForeignKey(x => x.StatusId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<AttendanceRecord>(e =>
            {
                e.ToTable("AttendanceRecords");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.PersonId, x.AttendanceDate }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.AttendanceDate });
                e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.AttendanceStatus).WithMany().HasForeignKey(x => x.AttendanceStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.CanonicalStatus).WithMany().HasForeignKey(x => x.CanonicalStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.ApprovedStatusOverride).WithMany().HasForeignKey(x => x.ApprovedStatusOverrideId).OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(x => x.ApprovedStatusOverrideReportId);
                e.HasOne(x => x.PlatformActionStatus).WithMany().HasForeignKey(x => x.PlatformActionStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.AttendanceEntryType).WithMany().HasForeignKey(x => x.AttendanceEntryTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.AttendanceWorkMode).WithMany(x => x.Records).HasForeignKey(x => x.AttendanceWorkModeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.VerificationStatus).WithMany().HasForeignKey(x => x.VerificationStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PlatformVerificationStatus).WithMany().HasForeignKey(x => x.PlatformVerificationStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.ApprovalRequest).WithMany().HasForeignKey(x => x.ApprovalRequestId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<StaffDirectoryRow>(e =>
            {
                e.HasNoKey();
                e.ToView("vw_StaffDirectory", "dbo");
                e.Property(x => x.EmployeeId).HasMaxLength(50);
                e.Property(x => x.FullName).HasMaxLength(200);
                e.Property(x => x.Department).HasMaxLength(200);
                e.Property(x => x.Designation).HasMaxLength(150);
                e.Property(x => x.PhotoUrl).HasMaxLength(1000);
                e.Property(x => x.ShiftStartTime).HasMaxLength(5);
                e.Property(x => x.ShiftEndTime).HasMaxLength(5);
                e.Property(x => x.TimeZoneId).HasMaxLength(100);
            });

            builder.Entity<EmployeeTimingSchedule>(e =>
            {
                e.ToTable("EmployeeTimingSchedules");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.TimeFrom).HasMaxLength(5);
                e.Property(x => x.TimeTo).HasMaxLength(5);
                e.Property(x => x.IsOn).HasDefaultValue(true);
                e.Property(x => x.WorkingMinutes).HasDefaultValue(0);
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.StaffId, x.ScheduleDate }).IsUnique();
                e.HasIndex(x => new { x.StaffId, x.ScheduleYear, x.ScheduleMonth });
                e.HasIndex(x => new { x.TenantId, x.ScheduleDate });
                e.HasOne(x => x.Staff).WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.HolidayType).WithMany().HasForeignKey(x => x.HolidayTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<AttendanceMapRule>(e =>
            {
                e.HasKey(x => x.Id);
                e.Property(x => x.ShiftCode).HasMaxLength(100).IsRequired();
                e.Property(x => x.TimeFrom).HasMaxLength(5).IsRequired();
                e.Property(x => x.TimeTo).HasMaxLength(5).IsRequired();
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.TenantId, x.StaffId }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.AttendanceEntryTypeId });
                e.HasOne(x => x.Staff).WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.AttendanceEntryType).WithMany().HasForeignKey(x => x.AttendanceEntryTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<AttendanceMapRuleReadRow>(e =>
            {
                e.HasNoKey();
                e.ToView("vw_AttendanceMapRules", "dbo");
                e.Property(x => x.AttendanceTypeCode).HasMaxLength(50);
                e.Property(x => x.AttendanceTypeName).HasMaxLength(100);
                e.Property(x => x.ShiftCode).HasMaxLength(100);
                e.Property(x => x.ShiftName).HasMaxLength(200);
                e.Property(x => x.TimeFrom).HasMaxLength(5);
                e.Property(x => x.TimeTo).HasMaxLength(5);
            });

            builder.Entity<AttendanceRuleSetting>(e =>
            {
                e.ToTable("AttendanceRuleSettings");
                e.HasKey(x => x.Id);
                e.Property(x => x.Reference).HasMaxLength(50).IsRequired();
                e.Property(x => x.RuleName).HasMaxLength(150).IsRequired();
                e.Property(x => x.Remarks).HasMaxLength(500).IsRequired(false);
                e.Property(x => x.CreatedByUserId).HasMaxLength(450).IsRequired(false);
                e.Property(x => x.ModifiedByUserId).HasMaxLength(450).IsRequired(false);
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.Property(x => x.WorkingMinutes).HasDefaultValue(540);
                e.Property(x => x.BeforeCheckInMinutes).HasDefaultValue(5);
                e.Property(x => x.AfterCheckOutMinutes).HasDefaultValue(0);
                e.Property(x => x.CheckInAdjustMinutes).HasDefaultValue(5);
                e.Property(x => x.CheckOutAdjustMinutes).HasDefaultValue(5);
                e.Property(x => x.AbsentAfterShiftStartMinutes).HasDefaultValue(120);
                e.Property(x => x.EarlyCheckoutAbsentAfterMinutes).HasDefaultValue(120);
                e.Property(x => x.MissingCheckoutAfterShiftEndMinutes).HasDefaultValue(120);
                e.Property(x => x.CameraVerificationToleranceMinutes).HasDefaultValue(10);
                e.Property(x => x.WeekendChargeValue).HasColumnType("decimal(6,2)").HasDefaultValue(0m);
                e.Property(x => x.AccountLockAbsentDays).HasDefaultValue(0);
                e.Property(x => x.AdjustAbsentDays).HasDefaultValue(0);
                e.Property(x => x.CompletedLateDeductionPercentage).HasColumnType("decimal(5,2)").HasDefaultValue(50m);
                e.Property(x => x.IsCompletedLateDeductionActive).HasDefaultValue(false);
                e.Property(x => x.IsActive).HasDefaultValue(true);
                e.HasIndex(x => new { x.TenantId, x.AttendanceEntryTypeId }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.IsActive, x.IsApproved });
                e.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.AttendanceEntryType).WithMany().HasForeignKey(x => x.AttendanceEntryTypeId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<WorkflowApprovalRequest>(e =>
            {
                e.ToTable("WorkflowApprovalRequests");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.ProcessCode).HasMaxLength(80).IsRequired();
                e.Property(x => x.EntityType).HasMaxLength(80).IsRequired();
                e.Property(x => x.EntityId).HasMaxLength(100).IsRequired();
                e.Property(x => x.RequestedByUserId).HasMaxLength(450).IsRequired();
                e.Property(x => x.StatusCode).HasMaxLength(20).IsRequired();
                e.Property(x => x.DecisionCode).HasMaxLength(40);
                e.Property(x => x.DecisionByUserId).HasMaxLength(450);
                e.Property(x => x.Comments).HasMaxLength(1000);
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.TenantId, x.ProcessCode, x.EntityType, x.EntityId, x.StatusCode });
                e.HasIndex(x => new { x.TenantId, x.StatusCode, x.CreatedDate });
            });

            builder.Entity<AttendanceRuleSettingReadRow>(e =>
            {
                e.HasNoKey();
                e.ToView("vw_AttendanceRuleSettings", "dbo");
                e.Property(x => x.AttendanceTypeCode).HasMaxLength(30);
                e.Property(x => x.AttendanceTypeName).HasMaxLength(100);
                e.Property(x => x.Reference).HasMaxLength(50);
                e.Property(x => x.RuleName).HasMaxLength(150);
                e.Property(x => x.WeekendChargeValue).HasColumnType("decimal(6,2)");
                e.Property(x => x.Remarks).HasMaxLength(500);
            });

            builder.Entity<AttendanceDeductionRequest>(e =>
            {
                e.ToTable("AttendanceDeductionRequests");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.Name).HasMaxLength(200).IsRequired();
                e.Property(x => x.UserId).HasMaxLength(100).IsRequired();
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.TenantId, x.DeductionYear, x.DeductionMonth });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<AttendanceWorkMode>(e =>
            {
                e.HasKey(x => x.Id);
                e.Property(x => x.Code).HasMaxLength(30).IsRequired();
                e.Property(x => x.Name).HasMaxLength(100).IsRequired();
                e.HasIndex(x => x.Code).IsUnique();
            });

            builder.Entity<AttendanceDailyReportRow>(e =>
            {
                e.HasNoKey();
                e.ToView(null);
            });

            builder.Entity<AttendanceDeductionReportRow>(e =>
            {
                e.HasNoKey();
                e.ToView(null);
                e.Property(x => x.StaffNumber).HasMaxLength(50);
                e.Property(x => x.EmployeeName).HasMaxLength(200);
                e.Property(x => x.JobTitle).HasMaxLength(150);
                e.Property(x => x.Department).HasMaxLength(200);
                e.Property(x => x.PerDay).HasColumnType("decimal(18,2)");
                e.Property(x => x.PerHour).HasColumnType("decimal(18,2)");
                e.Property(x => x.NetDeduction).HasColumnType("decimal(18,2)");
                e.Property(x => x.OvertimeBonusAmount).HasColumnType("decimal(18,2)");
                e.Property(x => x.FinalSalary).HasColumnType("decimal(18,2)");
            });

            builder.Entity<AttendancePolicy>(e =>
            {
                e.ToTable("AttendancePolicies"); e.HasKey(x => x.Id);
                e.Property(x => x.PolicyName).HasMaxLength(100).IsRequired();
                e.Property(x => x.TimeZoneId).HasMaxLength(100).IsRequired();
                e.HasIndex(x => x.TenantId).IsUnique().HasFilter("[IsActive] = 1");
                e.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PresentStatus).WithMany().HasForeignKey(x => x.PresentStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PlatformPresentStatus).WithMany().HasForeignKey(x => x.PlatformPresentStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.LateStatus).WithMany().HasForeignKey(x => x.LateStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PlatformLateStatus).WithMany().HasForeignKey(x => x.PlatformLateStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.CompletedLateStatus).WithMany().HasForeignKey(x => x.CompletedLateStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PlatformCompletedLateStatus).WithMany().HasForeignKey(x => x.PlatformCompletedLateStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.ShortLeaveStatus).WithMany().HasForeignKey(x => x.ShortLeaveStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PlatformShortLeaveStatus).WithMany().HasForeignKey(x => x.PlatformShortLeaveStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.EarlyDepartureStatus).WithMany().HasForeignKey(x => x.EarlyDepartureStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PlatformEarlyDepartureStatus).WithMany().HasForeignKey(x => x.PlatformEarlyDepartureStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.AbsentStatus).WithMany().HasForeignKey(x => x.AbsentStatusId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PlatformAbsentStatus).WithMany().HasForeignKey(x => x.PlatformAbsentStatusId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<VacancyCounter>(e =>
            {
                e.ToTable("VacancyCounters");
                e.HasKey(x => x.Prefix);
                e.Property(x => x.Prefix).HasMaxLength(200).IsRequired();
                e.Property(x => x.LastNumber).HasDefaultValue(0).IsRequired();
            });

            // ——— Features (Master Permissions) ——————————————————————————————————
            builder.Entity<Feature>(e =>
            {
                e.ToTable("Features");
                e.HasKey(x => x.PermissionId);
                e.Property(x => x.PermissionId).ValueGeneratedOnAdd();
                e.Property(x => x.FeatureKey).HasMaxLength(100).IsRequired();
                e.Property(x => x.FeatureName).HasMaxLength(150).IsRequired();
                e.Property(x => x.Module).HasMaxLength(100).IsRequired();
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");

                // Unique index on FeatureKey for backward compatibility lookups
                e.HasIndex(x => x.FeatureKey).IsUnique();
            });

            builder.Entity<StaffAccessGroup>(e =>
            {
                e.ToTable("StaffAccessGroups");
                e.HasKey(x => new { x.StaffId, x.GroupId });
                e.Property(x => x.AssignedDate)
                 .HasColumnType("datetime")
                 .HasDefaultValueSql("SYSUTCDATETIME()");

                e.HasOne(x => x.Staff)
                 .WithMany()
                 .HasForeignKey(x => x.StaffId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            // ——— DepartmentAccessMatrix (Legacy) ————————————————————————————————
            builder.Entity<DepartmentAccessMatrix>(e =>
            {
                e.ToTable("DepartmentAccessMatrix");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.GrantedDate)
                 .HasColumnType("datetime")
                 .HasDefaultValueSql("SYSUTCDATETIME()");
                e.Property(x => x.HasAccess).HasDefaultValue(false);

                // Unique composite index: one entry per StaffId + PermissionId
                e.HasIndex(x => new { x.StaffId, x.PermissionId }).IsUnique();

                // Optimized covering indexes for common query patterns
                e.HasIndex(x => x.StaffId);
                e.HasIndex(x => x.DeptId);
                e.HasIndex(x => x.PermissionId);

                e.HasOne(x => x.Staff)
                 .WithMany()
                 .HasForeignKey(x => x.StaffId)
                 .OnDelete(DeleteBehavior.Cascade);

                e.HasOne(x => x.Department)
                 .WithMany()
                 .HasForeignKey(x => x.DeptId)
                 .OnDelete(DeleteBehavior.Restrict);

                e.HasOne(x => x.Feature)
                 .WithMany()
                 .HasForeignKey(x => x.PermissionId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            // ——— RolePermission (Optimized) —————————————————————————————————————
            builder.Entity<RolePermission>(e =>
            {
                e.ToTable("RolePermissions");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.JobTitle).HasMaxLength(100).IsRequired();
                e.Property(x => x.IsAllowed).HasDefaultValue(false);
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");

                // Unique composite: one row per JobTitle + DeptId + PermissionId
                e.HasIndex(x => new { x.JobTitle, x.DeptId, x.PermissionId }).IsUnique();

                // Optimized covering indexes for fast role permission lookups
                e.HasIndex(x => x.JobTitle);
                e.HasIndex(x => new { x.JobTitle, x.DeptId });
                e.HasIndex(x => x.PermissionId);

                e.HasOne(x => x.Department)
                 .WithMany()
                 .HasForeignKey(x => x.DeptId)
                 .OnDelete(DeleteBehavior.Restrict)
                 .IsRequired(false);

                e.HasOne(x => x.Feature)
                 .WithMany(x => x.RolePermissions)
                 .HasForeignKey(x => x.PermissionId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            // NOTE: UserPermissionOverrides table dropped in V2 migration.
            //       All permission writes now go through StaffMenuAccess + AccessFeatures.

            // ——— Communication Center: AppLookupTypes ———————————————————————————
            builder.Entity<AppLookupType>(e =>
            {
                e.ToTable("AppLookupTypes");
                e.HasKey(x => x.LookupTypeId);
                e.Property(x => x.LookupTypeCode).HasMaxLength(100).IsRequired();
                e.Property(x => x.LookupTypeName).HasMaxLength(150).IsRequired();
                e.HasIndex(x => x.LookupTypeCode).IsUnique();
            });

            // ——— Communication Center: AppLookupValues ——————————————————————————
            builder.Entity<AppLookupValue>(e =>
            {
                e.ToTable("AppLookupValues");
                e.HasKey(x => x.LookupValueId);
                e.Property(x => x.ValueCode).HasMaxLength(100).IsRequired();
                e.Property(x => x.DisplayText).HasMaxLength(150).IsRequired();
                e.HasIndex(x => new { x.LookupTypeId, x.ValueCode }).IsUnique();
                e.HasOne(x => x.LookupType)
                 .WithMany(x => x.Values)
                 .HasForeignKey(x => x.LookupTypeId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            // ——— Communication Center: AppNotes —————————————————————————————————
            builder.Entity<AppNote>(e =>
            {
                e.ToTable("AppNotes");
                e.HasKey(x => x.NoteId);
                e.Property(x => x.Title).HasMaxLength(250).IsRequired();
                e.Property(x => x.NoteTypeCode).HasMaxLength(100).IsRequired();
                e.Property(x => x.SourceTypeCode).HasMaxLength(100).IsRequired();
                e.Property(x => x.PriorityCode).HasMaxLength(100).IsRequired();
                e.Property(x => x.VisibilityTypeCode).HasMaxLength(100).IsRequired();
                e.Property(x => x.OwnerIdentityUserId).HasMaxLength(450).IsRequired(false);
                e.HasIndex(x => x.OwnerIdentityUserId);
                e.HasIndex(x => new { x.TenantId, x.IsPublished, x.IsActive, x.IsDeleted })
                 .HasDatabaseName("IX_AppNotes_TenantId_PublishedActiveDeleted");
                e.HasIndex(x => new { x.IsPublished, x.IsActive, x.IsDeleted, x.StartDateUtc, x.EndDateUtc })
                 .HasDatabaseName("IX_AppNotes_PublishedActiveDeleted_Dates");
                e.HasOne<ApplicationUser>()
                 .WithMany()
                 .HasForeignKey(x => x.OwnerIdentityUserId)
                 .OnDelete(DeleteBehavior.SetNull);
                e.HasMany(x => x.Targets).WithOne(x => x.Note).HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
                e.HasMany(x => x.UserStatuses).WithOne(x => x.Note).HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
                e.HasMany(x => x.UserStates).WithOne(x => x.Note).HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
                e.HasMany(x => x.Attachments).WithOne(x => x.Note).HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            });

            // ——— Communication Center: AppNoteTargets ———————————————————————————
            builder.Entity<AppNoteTarget>(e =>
            {
                e.ToTable("AppNoteTargets");
                e.HasKey(x => x.NoteTargetId);
                e.Property(x => x.TargetTypeCode).HasMaxLength(100).IsRequired();
                e.Property(x => x.TargetValue).HasMaxLength(150).IsRequired();
                e.HasIndex(x => new { x.NoteId, x.TargetTypeCode, x.TargetValue })
                 .HasDatabaseName("IX_AppNoteTargets_NoteId_TypeValue");
                e.HasIndex(x => new { x.TargetTypeCode, x.TargetValue, x.NoteId })
                 .HasDatabaseName("IX_AppNoteTargets_TypeValueNoteId");
            });

            // ——— Communication Center: AppNoteUserStatuses (legacy) —————————————
            builder.Entity<AppNoteUserStatus>(e =>
            {
                e.ToTable("AppNoteUserStatuses");
                e.HasKey(x => x.NoteUserStatusId);
                e.Property(x => x.UserId).HasMaxLength(100).IsRequired();
                e.HasIndex(x => new { x.NoteId, x.UserId }).IsUnique();
            });

            // ——— Communication Center: AppNoteUserStates (per-staff) ————————————
            builder.Entity<AppNoteUserState>(e =>
            {
                e.ToTable("AppNoteUserStates");
                e.HasKey(x => x.AppNoteUserStateId);
                e.Property(x => x.StaffId).HasMaxLength(100).IsRequired();
                // One row per (NoteId, StaffId)
                e.HasIndex(x => new { x.NoteId, x.StaffId }).IsUnique();
                e.HasIndex(x => new { x.StaffId, x.NoteId })
                 .HasDatabaseName("IX_AppNoteUserStates_StaffId_NoteId");
            });

            // ——— Communication Center: AppNoteAttachments ——————————————————————
            builder.Entity<AppNoteAttachment>(e =>
            {
                e.ToTable("AppNoteAttachments");
                e.HasKey(x => x.AttachmentId);
            });

            // ——— Keyless query types (stored procedures / views) ————————————————
            builder.Entity<OrganizationVacancyPersonDto>().HasNoKey();
            builder.Entity<EmployeeByOrgAndRoleDto>().HasNoKey();
            builder.Entity<CustomerLedgerLegacyEligibleRow>().HasNoKey();

            // ——— Designations (JobTitles table — tenant-scoped) ———————————————
            builder.Entity<Designation>(e =>
            {
                e.ToTable("JobTitles");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.Name).HasColumnName("TitleName").HasMaxLength(100).IsRequired();
            });

            // ——— Designation: TenantId FK ——————————————————————————————————————
            builder.Entity<Designation>(e =>
            {
                e.Property(x => x.TenantId).IsRequired();
                e.HasIndex(x => x.TenantId);
                e.HasOne<Tenant>()
                 .WithMany()
                 .HasForeignKey(x => x.TenantId)
                 .OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
            });

            // ——— PersonContacts (one-to-many contacts per person) ———————————————
            builder.Entity<PersonContact>(e =>
            {
                e.ToTable("PersonContacts", table => table.HasCheckConstraint(
                    "CK_PersonContacts_Type",
                    "[ContactType] IN ('Email','PersonalEmail','Phone','WhatsApp','Emergency','Other')"));
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.ContactType).HasMaxLength(20).IsRequired();
                e.Property(x => x.ContactValue).HasMaxLength(256).IsRequired();
                e.Property(x => x.IsPrimary).HasDefaultValue(false);
                e.Property(x => x.CreatedDate).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => x.PersonId);
                e.HasIndex(x => new { x.PersonId, x.ContactType, x.IsPrimary, x.Id })
                    .IncludeProperties(x => x.ContactValue);
                e.HasOne(x => x.Person)
                 .WithMany(x => x.Contacts)
                 .HasForeignKey(x => x.PersonId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<PersonHrProfile>(e =>
            {
                e.ToTable("PersonHrProfiles");
                e.HasKey(x => x.PersonId);
                e.HasIndex(x => x.TenantId);
                e.HasIndex(x => new { x.TenantId, x.SalaryPackageId });
                e.HasOne(x => x.Person)
                 .WithOne()
                 .HasForeignKey<PersonHrProfile>(x => x.PersonId)
                 .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.SalaryPackage)
                 .WithMany()
                 .HasForeignKey(x => x.SalaryPackageId)
                 .OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<PersonEducation>(e =>
            {
                e.ToTable("PersonEducations");
                e.HasKey(x => x.EducationId);
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.SortOrder });
                e.HasOne(x => x.Person)
                 .WithMany()
                 .HasForeignKey(x => x.PersonId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<PersonExperience>(e =>
            {
                e.ToTable("PersonExperiences");
                e.HasKey(x => x.ExperienceId);
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.SortOrder });
                e.HasOne(x => x.Person)
                 .WithMany()
                 .HasForeignKey(x => x.PersonId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<PersonHrProfileReadRow>(e =>
            {
                e.HasNoKey();
                e.ToView("vw_PersonHrProfiles");
            });
            // ——— Vacancy: DesignationId FK ——————————————————————————————————————
            builder.Entity<Vacancy>(e =>
            {
                e.Property(x => x.DesignationId).HasColumnName("JobTitleId");
                e.Property(x => x.JobTitle).HasMaxLength(100);
                e.HasOne(x => x.DesignationNav)
                 .WithMany(x => x.Vacancies)
                 .HasForeignKey(x => x.DesignationId)
                 .OnDelete(DeleteBehavior.Restrict)
                 .IsRequired(false);
                e.HasIndex(x => x.DesignationId);
            });

            // ——— StaffMenuAccess (RBAC Tier-1) ——————————————————————————————————
            builder.Entity<StaffMenuAccess>(e =>
            {
                e.ToTable("StaffMenuAccess");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.IsAllow).HasDefaultValue(true);
                e.Property(x => x.GrantedDate).HasDefaultValueSql("SYSUTCDATETIME()");

                // One row per (staff + menu)
                e.HasIndex(x => new { x.StaffId, x.MenuId }).IsUnique();
                e.HasIndex(x => x.StaffId);
                e.HasIndex(x => x.MenuId);

                e.HasOne(x => x.Staff)
                 .WithMany()
                 .HasForeignKey(x => x.StaffId)
                 .OnDelete(DeleteBehavior.Cascade);

                e.HasOne(x => x.Menu)
                 .WithMany()
                 .HasForeignKey(x => x.MenuId)
                 .OnDelete(DeleteBehavior.Cascade);

                e.HasMany(x => x.AccessFeatures)
                 .WithOne(x => x.StaffMenuAccess)
                 .HasForeignKey(x => x.StaffMenuAccessId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            // ——— AccessFeatures (RBAC Tier-2) ———————————————————————————————————
            builder.Entity<AccessFeature>(e =>
            {
                e.ToTable("AccessFeatures");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.IsAllow).HasDefaultValue(true);

                // One row per (menuAccess + permission)
                e.HasIndex(x => new { x.StaffMenuAccessId, x.PermissionId }).IsUnique();
                e.HasIndex(x => x.StaffMenuAccessId);
                e.HasIndex(x => x.PermissionId);

                e.HasOne(x => x.Feature)
                 .WithMany()
                 .HasForeignKey(x => x.PermissionId)
                 .OnDelete(DeleteBehavior.Cascade);
                // StaffMenuAccess â†’ AccessFeatures cascade is configured on the parent side above
            });

            builder.Entity<PersonMenu>(e =>
            {
                e.ToTable("PersonMenus");
                e.HasKey(x => new { x.PersonId, x.MenuId });
                e.Property(x => x.GrantedBy).HasMaxLength(450);
                e.Property(x => x.GrantedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => x.MenuId);
                e.HasOne(x => x.Person)
                 .WithMany()
                 .HasForeignKey(x => x.PersonId)
                 .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.Menu)
                 .WithMany()
                 .HasForeignKey(x => x.MenuId)
                 .OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<PersonFeature>(e =>
            {
                e.ToTable("PersonFeatures");
                e.HasKey(x => new { x.PersonId, x.PermissionId });
                e.Property(x => x.GrantedBy).HasMaxLength(450);
                e.Property(x => x.GrantedOnUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => x.PermissionId);
                e.HasOne(x => x.Person)
                 .WithMany()
                 .HasForeignKey(x => x.PersonId)
                 .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.Feature)
                 .WithMany()
                 .HasForeignKey(x => x.PermissionId)
                 .OnDelete(DeleteBehavior.Cascade);
            });
            builder.Entity<StaffAssessment>().HasIndex(row => new
            {
                row.TenantId, row.AssessorPersonId, row.SubjectPersonId,
                row.AssessmentYear, row.AssessmentMonth
            }).IsUnique().HasFilter(null);
            builder.Entity<AssessmentBonusRule>().HasIndex(row => row.TenantId).IsUnique();
            builder.Entity<AssessmentSchedule>().HasIndex(row => new { row.TenantId, row.AssessmentYear, row.AssessmentMonth }).IsUnique();

            builder.Entity<ChatWorkspace>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.OrganizationTreeId }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<OrganizationTree>().WithMany().HasForeignKey(x => x.OrganizationTreeId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ChatContactRequest>(e =>
            {
                e.HasIndex(x => new { x.WorkspaceId, x.PairKey })
                    .IsUnique()
                    .HasFilter("[Status] = 'Pending'");
                e.HasIndex(x => new { x.TenantId, x.ReceiverPersonId, x.Status, x.CreatedOnUtc }).IsDescending(false, false, false, true);
                e.HasIndex(x => new { x.TenantId, x.SenderPersonId, x.Status, x.CreatedOnUtc }).IsDescending(false, false, false, true);
                e.HasIndex(x => new { x.TenantId, x.PairKey, x.Status });
                e.HasOne<ChatWorkspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.SenderPersonId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.ReceiverPersonId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ChatConversation>(e =>
            {
                e.HasIndex(x => new { x.WorkspaceId, x.DirectPairKey })
                    .IsUnique()
                    .HasFilter("[DirectPairKey] IS NOT NULL");
                e.HasIndex(x => new { x.TenantId, x.WorkspaceId, x.CreatedOnUtc }).IsDescending(false, false, true);
                e.HasIndex(x => new { x.TenantId, x.IsActive, x.CreatedOnUtc });
                e.HasOne<ChatWorkspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.CreatedByPersonId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ChatConversationMember>(e =>
            {
                e.HasIndex(x => new { x.ConversationId, x.PersonId }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.LeftOnUtc, x.ConversationId });
                e.HasIndex(x => new { x.TenantId, x.ConversationId, x.LeftOnUtc, x.PersonId });
                e.HasOne<ChatConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ChatMessage>(e =>
            {
                e.HasIndex(x => new { x.ConversationId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.ConversationId, x.Id }).IsDescending(false, false, true);
                e.HasIndex(x => new { x.TenantId, x.ConversationId, x.CreatedOnUtc }).IsDescending(false, false, true);
                e.HasIndex(x => new { x.TenantId, x.SenderPersonId, x.ClientMessageId }).IsUnique();
                e.HasOne<ChatConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.SenderPersonId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.ReplyToMessageId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ChatMessageReaction>(e =>
            {
                e.HasIndex(x => new { x.MessageId, x.PersonId, x.Emoji }).IsUnique();
                e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<ChatAttachment>(e =>
            {
                e.HasIndex(x => new { x.MessageId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.IsViewOnce, x.ViewOnceConsumedOnUtc, x.ViewOnceExpiredOnUtc });
                e.HasOne<ChatMessage>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<LibraryCategory>(e =>
            {
                e.HasIndex(x => x.Code).IsUnique();
                e.HasIndex(x => x.Name).IsUnique();
                e.HasIndex(x => new { x.IsActive, x.DisplayOrder });
            });

            builder.Entity<PayrollBenefitDefinition>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollBenefitRule>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.BenefitReference });
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollBenefitRuleOrganization>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.BenefitRuleId, x.OrganizationId }).IsUnique();
                e.HasIndex(x => x.BenefitRuleId);
                e.HasOne(x => x.BenefitRule).WithMany(x => x.OrganizationScopes)
                    .HasForeignKey(x => x.BenefitRuleId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollBenefitRuleContract>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.BenefitRuleId, x.ContractName }).IsUnique();
                e.HasIndex(x => x.BenefitRuleId);
                e.HasOne(x => x.BenefitRule).WithMany(x => x.ContractScopes)
                    .HasForeignKey(x => x.BenefitRuleId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollBenefitParameter>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Reference });
                e.HasIndex(x => new { x.TenantId, x.BenefitRuleId, x.Name }).IsUnique();
                e.HasOne(x => x.BenefitRule).WithMany(x => x.Parameters).HasForeignKey(x => x.BenefitRuleId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollBonusDistribution>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.BenefitParameterId }).IsUnique();
                e.HasOne(x => x.BenefitParameter).WithOne(x => x.BonusDistribution)
                    .HasForeignKey<PayrollBonusDistribution>(x => x.BenefitParameterId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollBonusDefinition>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollBonusRun>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.BenefitRuleId, x.Year, x.Month }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.RunNumber }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.Status, x.Year, x.Month });
                e.HasOne(x => x.BenefitRule).WithMany().HasForeignKey(x => x.BenefitRuleId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollBonusLine>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.BonusRunId, x.PersonId }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.IsPaid });
                e.HasOne(x => x.BonusRun).WithMany(x => x.Lines).HasForeignKey(x => x.BonusRunId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollRun>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Year, x.Month }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.RunNumber }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.OrganizationId, x.Year, x.Month });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollPeriodAdjustment>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.StartDate });
                e.HasIndex(x => new { x.TenantId, x.OrganizationId });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollHourlyPay>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.Year, x.Month }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.OrganizationId, x.Year, x.Month });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollMonthlyAdjustment>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.Year, x.Month }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.OrganizationId, x.Year, x.Month });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<WorkflowPinPolicy>(e =>
            {
                e.HasQueryFilter(row => _tenantService != null && !_tenantService.IsSuperAdmin &&
                    _tenantService.TenantId != null && row.TenantId == _tenantService.TenantId);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<ProcessActionAuthority>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.ProcessCode, x.ActionCode, x.StaffId }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.ProcessCode, x.ActionCode, x.IsActive });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<StaffVacancy>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollLine>(e =>
            {
                e.Property(x => x.IsAttendanceDeductionActive).HasDefaultValue(true);
                e.HasIndex(x => new { x.TenantId, x.PayrollRunId, x.PersonId }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.OrganizationId, x.Year, x.Month });
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.IsPaid });
                e.HasOne(x => x.PayrollRun).WithMany(x => x.Lines).HasForeignKey(x => x.PayrollRunId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<EobiSetting>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.EffectiveFrom });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollTaxSlab>(e =>
            {
                e.Property(x => x.SlabName).HasMaxLength(80).IsRequired();
                e.Property(x => x.RateType).HasMaxLength(80);
                // Retain inactive historical bands alongside the current active set,
                // including owner-imported rules with an intentionally blank year.
                e.HasIndex(x => new { x.TenantId, x.TaxYear, x.FromAmount })
                    .IsUnique().HasFilter("[IsActive] = 1");
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollStaffTax>(e =>
            {
                e.ToTable("PayrollStaffTaxes");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.TaxRef).HasMaxLength(80).IsRequired();
                e.Property(x => x.FullName).HasMaxLength(200).IsRequired();
                e.Property(x => x.StaffNumber).HasMaxLength(50);
                e.Property(x => x.Department).HasMaxLength(200);
                e.Property(x => x.Designation).HasMaxLength(200);
                e.Property(x => x.Frequency).HasMaxLength(30);
                e.HasIndex(x => new { x.TenantId, x.TaxRef }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.DateFrom });
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollTaxParameter>(e =>
            {
                e.ToTable("PayrollTaxParameters");
                e.HasKey(x => x.Id);
                e.HasIndex(x => x.TenantId);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<EobiEligibility>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.PersonId }).IsUnique();
                e.HasOne(x => x.Person).WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<StaffMonthlyEobi>(e =>
            {
                e.ToTable("StaffMonthlyEobis");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.FullName).HasMaxLength(200).IsRequired();
                e.Property(x => x.StaffNumber).HasMaxLength(50);
                e.Property(x => x.Department).HasMaxLength(200);
                e.Property(x => x.Designation).HasMaxLength(200);
                e.Property(x => x.EobiRef).HasMaxLength(80);
                e.Property(x => x.Remarks).HasMaxLength(500);
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.Year, x.Month }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.Year, x.Month });
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayScaleRuleRegistration>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.RuleType, x.Name }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.DateFrom, x.DateTo });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayrollGridStyleRule>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Category, x.ColumnKey }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.Category, x.DisplayOrder });
                e.Property(x => x.Category).HasMaxLength(40);
                e.Property(x => x.ColumnKey).HasMaxLength(80);
                e.Property(x => x.Caption).HasMaxLength(80);
                e.Property(x => x.BackgroundColor).HasMaxLength(20);
                e.Property(x => x.FontColor).HasMaxLength(20);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayScaleAllowance>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.AllowanceCategory, x.SalaryScaleId, x.AllowanceTypeId });
                e.HasIndex(x => new { x.TenantId, x.DesignationId });
                e.HasIndex(x => new { x.TenantId, x.ShiftLookupValueId });
                e.HasIndex(x => new { x.TenantId, x.AllowanceReference });
                e.HasOne(x => x.SalaryScale).WithMany().HasForeignKey(x => x.SalaryScaleId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.AllowanceType).WithMany().HasForeignKey(x => x.AllowanceTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Designation).WithMany().HasForeignKey(x => x.DesignationId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.ShiftLookupValue).WithMany().HasForeignKey(x => x.ShiftLookupValueId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayScaleTada>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.TadaReference }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.SalaryScaleId, x.TadaTypeId, x.Name }).IsUnique();
                e.HasOne(x => x.SalaryScale).WithMany().HasForeignKey(x => x.SalaryScaleId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.TadaType).WithMany().HasForeignKey(x => x.TadaTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayScaleLeave>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.LeaveReference }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.SalaryScaleId, x.LeaveTypeId, x.Name }).IsUnique();
                e.HasOne(x => x.SalaryScale).WithMany().HasForeignKey(x => x.SalaryScaleId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.LeaveType).WithMany().HasForeignKey(x => x.LeaveTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<PayRule>(e =>
            {
                e.Property(x => x.RuleType).HasMaxLength(50).HasDefaultValue("Standard");
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SalaryPackage>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
                e.HasOne(x => x.SalaryScale).WithMany().HasForeignKey(x => x.SalaryScaleId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PayRule).WithMany().HasForeignKey(x => x.PayRuleId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<LibraryType>(e =>
            {
                e.HasIndex(x => new { x.ParentId, x.Code }).IsUnique().HasFilter(null);
                e.HasIndex(x => new { x.ParentId, x.Name }).IsUnique().HasFilter(null);
                e.HasIndex(x => new { x.ParentId, x.IsActive, x.DisplayOrder });
                e.HasOne(x => x.LibraryCategory).WithMany().HasForeignKey(x => x.LibraryCategoryId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.ParentType).WithMany(x => x.SubTypes).HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<LibraryDocument>(e =>
            {
                e.Property(x => x.AssetKind).HasDefaultValue("Document");
                e.HasIndex(x => new { x.TenantId, x.DocumentReference }).IsUnique().HasFilter("[DocumentReference] IS NOT NULL");
                e.HasIndex(x => new { x.TenantId, x.LibraryTypeId, x.IsActive, x.CreatedOnUtc });
                e.HasIndex(x => new { x.TenantId, x.AssetKind, x.LibraryTypeId, x.IsActive, x.CreatedOnUtc });
                e.HasIndex(x => new { x.TenantId, x.Title });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.LibraryType).WithMany(x => x.Documents).HasForeignKey(x => x.LibraryTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.LibrarySubType).WithMany().HasForeignKey(x => x.LibrarySubTypeId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<LibraryTemplate>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.LibraryTypeId, x.IsActive, x.CreatedOnUtc });
                e.HasIndex(x => new { x.TenantId, x.Name });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.LibraryType).WithMany(x => x.Templates).HasForeignKey(x => x.LibraryTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.LibrarySubType).WithMany().HasForeignKey(x => x.LibrarySubTypeId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<LibraryHardCopyLocation>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.LibraryDocumentId }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.LibraryDocument).WithOne(x => x.HardCopyLocation)
                    .HasForeignKey<LibraryHardCopyLocation>(x => x.LibraryDocumentId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<RoznamchaLibraryDocument>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.RoznamchaEntryId, x.LibraryDocumentId }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.LibraryDocumentId });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.RoznamchaEntry).WithMany(x => x.LibraryDocuments)
                    .HasForeignKey(x => x.RoznamchaEntryId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.LibraryDocument).WithMany(x => x.RoznamchaLinks)
                    .HasForeignKey(x => x.LibraryDocumentId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<GeneratedInvoice>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.InvoiceNumber }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.IssueDate, x.Status });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<GeneratedInvoiceLine>(e =>
            {
                e.HasIndex(x => new { x.InvoiceId, x.DisplayOrder });
                e.HasOne(x => x.Invoice).WithMany(x => x.Lines).HasForeignKey(x => x.InvoiceId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<AttendanceDailyFinalization>(e =>
            {
                e.ToTable("AttendanceDailyFinalizations");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).ValueGeneratedOnAdd();
                e.Property(x => x.State).HasMaxLength(30).IsRequired();
                e.Property(x => x.LastEvaluatedDateUtc).HasDefaultValueSql("SYSUTCDATETIME()");
                e.HasIndex(x => new { x.TenantId, x.PersonId, x.AttendanceDate }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.AttendanceDate, x.IsFinalized });
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<StaffVacancy>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AttendanceRecord>().WithMany().HasForeignKey(x => x.AttendanceRecordId).OnDelete(DeleteBehavior.SetNull);
            });

            builder.Entity<ChatRuleSetting>(e =>
            {
                e.HasIndex(x => x.TenantId).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
            });

            builder.Entity<ChatBlock>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.BlockerPersonId, x.BlockedPersonId }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.BlockedPersonId, x.BlockerPersonId });
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.BlockerPersonId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<Person>().WithMany().HasForeignKey(x => x.BlockedPersonId).OnDelete(DeleteBehavior.Restrict);
            });

            builder.Entity<IdempotencyRecord>(e =>
            {
                e.ToTable("IdempotencyRecords", "Infrastructure");
                e.HasKey(x => x.Id);
                e.Property(x => x.ScopeHash).HasMaxLength(32).IsFixedLength();
                e.Property(x => x.RequestHash).HasMaxLength(32).IsFixedLength();
                e.Property(x => x.UserId).HasMaxLength(450);
                e.Property(x => x.HttpMethod).HasMaxLength(16);
                e.Property(x => x.RequestPath).HasMaxLength(1024);
                e.Property(x => x.ResponseContentType).HasMaxLength(256);
                e.Property(x => x.FailureReason).HasMaxLength(500);
                e.Property(x => x.RowVersion).IsRowVersion();
                e.HasIndex(x => new { x.ScopeHash, x.IdempotencyKey }).IsUnique();
                e.HasIndex(x => x.ExpiresUtc);
                e.HasIndex(x => new { x.Status, x.LeaseExpiresUtc });
            });

            // ── Accounts / ROZ module ───────────────────────────────────────────
            builder.Entity<RoznamchaEntry>(e =>
            {
                e.ToTable(tb => tb.HasTrigger("trg_BankSettleHold_RoznamchaEntries"));
                e.HasOne<PlatformSettingStatus>().WithMany().HasForeignKey(x => x.EnterStatusId).OnDelete(DeleteBehavior.Restrict);
                e.Property(x => x.UpdatedOnUtc).IsConcurrencyToken();
                e.HasIndex(x => new { x.TenantId, x.TransDate });
                // Every live row in a tenant must use a distinct journal Ref (legacy + manual).
                e.HasIndex(x => new { x.TenantId, x.Ref }).IsUnique()
                    .HasFilter("[Ref] IS NOT NULL AND [IsDeleted] = 0");
                e.HasIndex(x => new { x.LegacyOrganizationId, x.LegacyEntryId })
                    .IsUnique()
                    .HasFilter("[LegacyOrganizationId] IS NOT NULL AND [LegacyEntryId] IS NOT NULL");
                e.HasIndex(x => new { x.TenantId, x.CategoryId, x.TransDate });
                e.HasIndex(x => new { x.TenantId, x.RoznamchaTypeId, x.TransDate });
                e.HasIndex(x => new { x.TenantId, x.ProductId });
                e.HasIndex(x => new { x.TenantId, x.InternalTransferGroupId, x.RoznamchaTypeId })
                    .IsUnique().HasFilter("[InternalTransferGroupId] IS NOT NULL");
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.FromAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.ToAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<StaffVacancy>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<SaleRoznamchaProduct>().WithMany()
                    .HasForeignKey(x => new { x.TenantId, x.ProductId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsChartAccount>(e =>
            {
                // Preserve legacy account numbers exactly. Historical tenant data can
                // contain more than one account with the same displayed account number.
                e.HasIndex(x => new { x.TenantId, x.AccountNumber });
                e.HasIndex(x => new { x.TenantId, x.CategoryId });
                e.HasIndex(x => new { x.TenantId, x.ParentId });
                // Legacy chart data can intentionally share a display code (for example BNK-10).
                e.HasIndex(x => new { x.TenantId, x.AccountCode }).HasFilter("[AccountCode] IS NOT NULL");
                e.HasIndex(x => new { x.TenantId, x.AccountReference }).IsUnique().HasFilter("[AccountReference] IS NOT NULL");
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsCategory>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCategoryType>().WithMany().HasForeignKey(x => x.CategoryTypeId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsCategoryType>(e =>
            {
                e.HasIndex(x => x.Name).IsUnique();
            });
            builder.Entity<AccountsRoznamchaType>(e =>
            {
                e.HasIndex(x => x.Code).IsUnique();
            });
            builder.Entity<AccountsEntryStatus>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsTransType>(e =>
            {
                e.HasIndex(x => x.Code).IsUnique();
            });
            builder.Entity<AccountsTransMode>(e =>
            {
                e.HasIndex(x => x.Code).IsUnique();
            });
            builder.Entity<AccountsCurrency>(e =>
            {
                e.HasIndex(x => x.Code).IsUnique();
            });
            builder.Entity<AccountsDateLabel>(e =>
            {
                e.HasIndex(x => x.Code).IsUnique();
            });
            builder.Entity<AccountsModuleSettings>(e =>
            {
                e.HasKey(x => x.TenantId);
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.BillingCategoryId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.DefaultFromAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.DefaultToAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCurrency>().WithMany().HasForeignKey(x => x.DefaultCurrencyId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsRoznamchaType>().WithMany().HasForeignKey(x => x.PaymentRozTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsRoznamchaType>().WithMany().HasForeignKey(x => x.ReceiptRozTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CopayCategoryId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.CopayHoldingAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.CopayMerchantClearingAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.CopayMerchantAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCurrency>().WithMany().HasForeignKey(x => x.CopayCurrencyId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsRoznamchaType>().WithMany().HasForeignKey(x => x.CopayReceiptTypeId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<BillingRoznamchaImport>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.UploadedOnUtc });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<BankStatement>(e =>
            {
                e.ToTable(tb => tb.HasTrigger("trg_BankSettleHold_BankStatements"));
                // Simultaneous approval and manual settlement must not both claim the same line.
                e.Property(x => x.IsSettled).IsConcurrencyToken();
                e.Property(x => x.MatchedRoznamchaEntryId).IsConcurrencyToken();
                e.HasIndex(x => new { x.TenantId, x.StatementDate });
                e.HasIndex(x => new { x.TenantId, x.IsMatched });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.ChartAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<RoznamchaEntry>().WithMany().HasForeignKey(x => x.MatchedRoznamchaEntryId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<EMarketingSalesRozEntry>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.AccountId, x.TransDate });
                e.HasIndex(x => new { x.TenantId, x.TransDate });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaCompany>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaPlatform>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.CompanyId, x.Name }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.CompanyId, x.Code }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Company).WithMany(x => x.Platforms)
                    .HasForeignKey(x => new { x.TenantId, x.CompanyId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaProductCategory>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.PlatformId, x.Name }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.PlatformId, x.Code }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Platform).WithMany(x => x.ProductCategories)
                    .HasForeignKey(x => new { x.TenantId, x.PlatformId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaProduct>(e =>
            {
                e.Property(x => x.PurchasePrice).HasPrecision(18, 2);
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.ProductCode }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.ProductCategoryId, x.Name })
                    .IsUnique()
                    .HasFilter("[IsDeleted] = 0");
                e.HasIndex(x => new { x.TenantId, x.IsDeleted, x.IsActive });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.ProductCategory).WithMany(x => x.Products)
                    .HasForeignKey(x => new { x.TenantId, x.ProductCategoryId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Currency).WithMany()
                    .HasForeignKey(x => x.CurrencyId)
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaPurchaseImport>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.FileHash }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.CreatedOnUtc });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaStockReceipt>(e =>
            {
                e.Property(x => x.UnitCost).HasPrecision(18, 2);
                e.Property(x => x.TotalPurchaseCost).HasColumnName("Debit").HasPrecision(18, 2);
                e.Property(x => x.UsdAmount).HasColumnName("UsdAmt").HasPrecision(18, 2);
                e.Property(x => x.ExchangeRate).HasPrecision(18, 6);
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.ProductId, x.PurchasedOnUtc, x.Id });
                e.HasIndex(x => new { x.TenantId, x.ProductId, x.RemainingQuantity });
                e.HasIndex(x => new { x.TenantId, x.Reference });
                e.HasIndex(x => x.RoznamchaEntryId)
                    .IsUnique()
                    .HasFilter("[RoznamchaEntryId] IS NOT NULL AND [PlatformBatchId] IS NULL")
                    .HasDatabaseName("IX_SaleRoznamchaStockReceipts_RoznamchaEntryId");
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<RoznamchaEntry>().WithMany()
                    .HasForeignKey(x => x.RoznamchaEntryId)
                    .OnDelete(DeleteBehavior.Restrict)
                    .HasConstraintName("FK_SaleRoznamchaStockReceipts_RoznamchaEntry");
                e.HasOne(x => x.Product).WithMany(x => x.StockReceipts)
                    .HasForeignKey(x => new { x.TenantId, x.ProductId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Currency).WithMany()
                    .HasForeignKey(x => x.CurrencyId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany()
                    .HasForeignKey(x => x.FromAccountId)
                    .OnDelete(DeleteBehavior.Restrict)
                    .HasConstraintName("FK_SaleRoznamchaStockReceipts_FromAccount");
                e.HasOne<AccountsChartAccount>().WithMany()
                    .HasForeignKey(x => x.ToAccountId)
                    .OnDelete(DeleteBehavior.Restrict)
                    .HasConstraintName("FK_SaleRoznamchaStockReceipts_ToAccount");
                e.HasOne<SaleRoznamchaInventoryPlatformBatch>()
                    .WithMany(x => x.StockReceipts)
                    .HasForeignKey(x => x.PlatformBatchId)
                    .OnDelete(DeleteBehavior.Restrict)
                    .IsRequired(false);
            });
            builder.Entity<SaleRoznamchaInventoryPlatformBatch>(e =>
            {
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasIndex(x => new { x.TenantId, x.RoznamchaEntryId, x.PlatformId });
            });
            builder.Entity<SaleRoznamchaInventoryMovement>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.ProductId, x.CreatedOnUtc });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Product).WithMany(x => x.Movements)
                    .HasForeignKey(x => new { x.TenantId, x.ProductId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaSaleStatus>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaPaidStatus>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaChargeLabel>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaLocation>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaTransactionDateLabel>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaAmountEffect>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasCheckConstraint("CK_SaleRoznamchaAmountEffects_Multiplier", "[Multiplier] IN (-1, 1)");
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaDailySale>(e =>
            {
                e.Property(x => x.UnitCost).HasPrecision(18, 2);
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.CreatedOnUtc });
                e.HasIndex(x => new { x.TenantId, x.ProductId, x.CreatedOnUtc });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Product).WithMany()
                    .HasForeignKey(x => new { x.TenantId, x.ProductId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.SaleStatus).WithMany(x => x.Sales)
                    .HasForeignKey(x => new { x.TenantId, x.SaleStatusId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.UnitCostCurrency).WithMany()
                    .HasForeignKey(x => x.UnitCostCurrencyId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.SaleCurrency).WithMany()
                    .HasForeignKey(x => x.SaleCurrencyId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PayChargeEffect).WithMany(x => x.PayChargeSales)
                    .HasForeignKey(x => new { x.TenantId, x.PayChargeEffectId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Invoice).WithMany(x => x.Lines)
                    .HasForeignKey(x => new { x.TenantId, x.InvoiceId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaInvoice>(e =>
            {
                e.HasAlternateKey(x => new { x.TenantId, x.Id });
                e.HasIndex(x => new { x.TenantId, x.ReceiptNumber }).IsUnique();
                e.HasIndex(x => new { x.TenantId, x.CreatedOnUtc });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.SaleStatus).WithMany()
                    .HasForeignKey(x => new { x.TenantId, x.SaleStatusId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.SaleCurrency).WithMany().HasForeignKey(x => x.SaleCurrencyId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.PayChargeEffect).WithMany()
                    .HasForeignKey(x => new { x.TenantId, x.PayChargeEffectId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaInvoiceCharge>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.InvoiceId, x.ChargeLabelId });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Invoice).WithMany(x => x.Charges)
                    .HasForeignKey(x => new { x.TenantId, x.InvoiceId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.ChargeLabel).WithMany()
                    .HasForeignKey(x => new { x.TenantId, x.ChargeLabelId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaInvoiceTransactionDate>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.InvoiceId, x.DateLabelId });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Invoice).WithMany(x => x.TransactionDates)
                    .HasForeignKey(x => new { x.TenantId, x.InvoiceId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.DateLabel).WithMany()
                    .HasForeignKey(x => new { x.TenantId, x.DateLabelId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id }).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaDailySaleCharge>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.DailySaleId, x.ChargeLabelId });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.DailySale).WithMany(x => x.Charges)
                    .HasForeignKey(x => new { x.TenantId, x.DailySaleId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.ChargeLabel).WithMany(x => x.Charges)
                    .HasForeignKey(x => new { x.TenantId, x.ChargeLabelId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaDailySaleTransactionDate>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.DailySaleId, x.DateLabelId });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.DailySale).WithMany(x => x.TransactionDates)
                    .HasForeignKey(x => new { x.TenantId, x.DailySaleId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne(x => x.DateLabel).WithMany(x => x.Dates)
                    .HasForeignKey(x => new { x.TenantId, x.DateLabelId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<SaleRoznamchaInventoryMovement>()
                .HasOne(x => x.DailySale).WithMany(x => x.InventoryMovements)
                .HasForeignKey(x => new { x.TenantId, x.DailySaleId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id })
                .OnDelete(DeleteBehavior.Restrict);
            builder.Entity<SaleRoznamchaInventoryMovement>()
                .HasOne(x => x.StockReceipt).WithMany()
                .HasForeignKey(x => new { x.TenantId, x.StockReceiptId })
                .HasPrincipalKey(x => new { x.TenantId, x.Id })
                .OnDelete(DeleteBehavior.Restrict);
            builder.Entity<SaleRoznamchaDailySaleStockAllocation>(e =>
            {
                e.Property(x => x.UnitCost).HasPrecision(18, 2);
                e.HasIndex(x => new { x.TenantId, x.DailySaleId, x.StockReceiptId }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.DailySale).WithMany(x => x.StockAllocations)
                    .HasForeignKey(x => new { x.TenantId, x.DailySaleId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.StockReceipt).WithMany(x => x.SaleAllocations)
                    .HasForeignKey(x => new { x.TenantId, x.StockReceiptId })
                    .HasPrincipalKey(x => new { x.TenantId, x.Id })
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne(x => x.Currency).WithMany()
                    .HasForeignKey(x => x.CurrencyId)
                    .OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<RoznamchaEntryProcessLog>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.RoznamchaEntryId, x.ProcessedOnUtc });
                e.HasIndex(x => x.LegacyLogId).IsUnique().HasFilter("[LegacyLogId] IS NOT NULL");
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<RoznamchaEntry>().WithMany().HasForeignKey(x => x.RoznamchaEntryId).OnDelete(DeleteBehavior.Cascade).IsRequired(false);
            });
            builder.Entity<RoznamchaEntryAccess>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.RoznamchaEntryId, x.DepartmentId, x.StaffId })
                    .IsUnique()
                    .HasFilter("[RoznamchaEntryId] IS NOT NULL");
                e.HasIndex(x => x.LegacyAccessId).IsUnique().HasFilter("[LegacyAccessId] IS NOT NULL");
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<RoznamchaEntry>().WithMany().HasForeignKey(x => x.RoznamchaEntryId).OnDelete(DeleteBehavior.Cascade).IsRequired(false);
                e.HasOne<StaffVacancy>().WithMany().HasForeignKey(x => x.StaffId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsEntryDocument>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.RoznamchaEntryId });
                e.HasIndex(x => new { x.TenantId, x.AnnualReportHeaderId });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<RoznamchaEntry>().WithMany().HasForeignKey(x => x.RoznamchaEntryId).OnDelete(DeleteBehavior.SetNull);
                e.HasOne<AnnualReportHeader>().WithMany().HasForeignKey(x => x.AnnualReportHeaderId).OnDelete(DeleteBehavior.Cascade);
            });
            builder.Entity<AccountsReportFilter>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsReportFilterCategory>(e =>
            {
                e.HasKey(x => new { x.ReportFilterId, x.CategoryId });
                e.HasOne<AccountsReportFilter>().WithMany(x => x.Categories).HasForeignKey(x => x.ReportFilterId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsReportFilterAccount>(e =>
            {
                e.HasKey(x => new { x.ReportFilterId, x.AccountId });
                e.HasOne<AccountsReportFilter>().WithMany(x => x.Accounts).HasForeignKey(x => x.ReportFilterId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsReportFilterSubAccount>(e =>
            {
                e.HasKey(x => new { x.ReportFilterId, x.SubAccountId });
                e.HasOne<AccountsReportFilter>().WithMany(x => x.SubAccounts).HasForeignKey(x => x.ReportFilterId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.SubAccountId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsProject>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsProjectCostRule>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Name });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<RoznamchaEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AccountsTaxType>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<ReminderReceivable>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Ref }).IsUnique().HasFilter("[Ref] IS NOT NULL AND [Ref] <> N''");
                e.HasIndex(x => new { x.TenantId, x.DueDate });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AppLookupValue>().WithMany().HasForeignKey(x => x.AccountTypeId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderReceivables_AccountType");
                e.HasOne<AppLookupValue>().WithMany().HasForeignKey(x => x.ReminderTypeId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderReceivables_ReminderType");
                e.HasOne<AppLookupValue>().WithMany().HasForeignKey(x => x.InvoiceTypeId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderReceivables_InvoiceType");
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderReceivables_Category");
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.FromAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.ToCategoryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderReceivables_ToCategory");
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.ToAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<FrequencyType>().WithMany().HasForeignKey(x => x.FrequencyTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsTransType>().WithMany().HasForeignKey(x => x.TransTypeId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<ReminderPayable>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Ref }).IsUnique().HasFilter("[Ref] IS NOT NULL AND [Ref] <> N''");
                e.HasIndex(x => new { x.TenantId, x.DueDate });
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AppLookupValue>().WithMany().HasForeignKey(x => x.AccountTypeId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderPayables_AccountType");
                e.HasOne<AppLookupValue>().WithMany().HasForeignKey(x => x.ReminderTypeId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderPayables_ReminderType");
                e.HasOne<AppLookupValue>().WithMany().HasForeignKey(x => x.InvoiceTypeId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderPayables_InvoiceType");
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderPayables_Category");
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.FromAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.ToCategoryId).OnDelete(DeleteBehavior.Restrict).HasConstraintName("FK_ReminderPayables_ToCategory");
                e.HasOne<AccountsChartAccount>().WithMany().HasForeignKey(x => x.ToAccountId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<FrequencyType>().WithMany().HasForeignKey(x => x.FrequencyTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsTransType>().WithMany().HasForeignKey(x => x.TransTypeId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AnnualReportType>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.Code }).IsUnique().HasFilter("[TenantId] IS NOT NULL");
                e.HasIndex(x => x.Code).IsUnique().HasFilter("[TenantId] IS NULL");
            });
            builder.Entity<AnnualReportFilter>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.ReportTypeId, x.CategoryId }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AnnualReportType>().WithMany().HasForeignKey(x => x.ReportTypeId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AnnualReportHeader>(e =>
            {
                e.HasIndex(x => new { x.TenantId, x.ReportTypeCode, x.FiscalYear }).IsUnique();
                e.HasOne<Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            });
            builder.Entity<AnnualReportLine>(e =>
            {
                e.HasIndex(x => x.HeaderId);
                e.HasOne<AnnualReportHeader>().WithMany().HasForeignKey(x => x.HeaderId).OnDelete(DeleteBehavior.Cascade);
                e.HasOne<AccountsCategory>().WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
            });
        }

        private static void ConfigurePlatformTypeTable<TEntity>(ModelBuilder builder, string tableName)
            where TEntity : PlatformTypeTableRow
        {
            var entity = builder.Entity<TEntity>();
            // Keep all independent tenant-owned masters together in SQL Server.
            // The common schema makes the database easy to browse without
            // changing the existing tenant boundary or authorization model.
            entity.ToTable(tableName, "PlatformTypes");
            entity.HasIndex(x => new { x.TenantId, x.Code }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
            entity.HasIndex(x => new { x.TenantId, x.DisplayOrder });
        }

        private static void ConfigurePlatformSettingNameTable<TEntity>(ModelBuilder builder, string tableName)
            where TEntity : PlatformSettingNamedRow
        {
            var entity = builder.Entity<TEntity>();
            entity.ToTable(tableName, "PlatformSettings");
            entity.HasIndex(x => x.Name).IsUnique();
        }
    }
}



