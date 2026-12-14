using System.Globalization;
using System.Security.Claims;
using System.Data.Common;
using AryamanBMS.Data;
using AryamanBMS.Database.Context;
using AryamanBMS.Services.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace AryamanBMS.Services;

public sealed class CommandPaletteRecordSearch(
    ApplicationDbContext context,
    CompanyDocumentDbContext companyDocuments,
    FinancialAuditDocumentDbContext auditDocuments,
    NoticeDbContext notices,
    DailyWorkReportDbContext workReports,
    IProjectAccessService projectAccess,
ILogger<CommandPaletteRecordSearch> logger)
{
    public sealed record Match(
        string Type, string Label, string? Detail, bool ExactMatch,
        string Controller, string Action, object RouteValues);

    private sealed class Candidate
    {
        public int Id { get; init; }
        public required string Label { get; init; }
        public required string? Key { get; init; }
        public string? Detail { get; init; }
    }

    public async Task<(IReadOnlyList<Match> Matches, bool IsPartial)> SearchAsync(
    ClaimsPrincipal user, string term, string? type, string? module,
    CancellationToken cancellationToken)
    {
        var matches = new List<Match>();
        bool isPartial = false;
        var admin = user.IsInRole("Admin");
        var hr = user.IsInRole("HR");
        var master = user.IsInRole("Master");
        var employee = user.IsInRole("Employee");
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        var ownsEmployee = context.Employees.Where(x => userId != null && x.ApplicationUserId == userId)
            .Select(x => x.Id);

        bool Wants(string kind, string section) =>
            (string.IsNullOrEmpty(type) || type == kind)
            && (string.IsNullOrEmpty(module) || module == section);

        // Each source supplies an authorized query and projects only fields used in search.
        async Task AddAsync(
            string kind, string section, string controller, IQueryable<Candidate> query,
            string action = "Details", Func<Candidate, object>? route = null)
        {
            if (!Wants(kind, section))
                return;

            List<Candidate> rows;

            try
            {
                if (kind == "payment-batch")
                {
                    throw new InvalidOperationException("Local test: payment batch lookup failed.");
                }
                rows = await query
                    .Where(x => x.Label.Contains(term) || (x.Key != null && x.Key.Contains(term)))
                    .OrderByDescending(x => x.Key == term || x.Label == term)
                    .ThenBy(x => x.Label)
                    .ThenBy(x => x.Id)
                    .Take(6)
                    .ToListAsync(cancellationToken);
            }
            catch (Exception ex) when (
                !cancellationToken.IsCancellationRequested &&
                (ex is DbException or InvalidOperationException))
            {
                isPartial = true;
                logger.LogWarning(ex, "Command Palette lookup failed for {RecordType}.", kind);
                return;
            }

            foreach (var row in rows)
            {
                matches.Add(new Match(kind, row.Label, row.Detail,
                    string.Equals(row.Key, term, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(row.Label, term, StringComparison.OrdinalIgnoreCase),
                    controller, action, route?.Invoke(row) ?? new { id = row.Id }));
            }
        }

        const string accounts = "accounts";
        const string projects = "projects";
        const string administration = "administration";
        const string workspace = "my-workspace";

        if (admin || master)
        {
            await AddAsync("invoice", accounts, "Invoice",
                context.Invoices.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.InvoiceId,
                        Label = x.InvoiceNo,
                        Key = x.InvoiceNo,
                        Detail = x.InvoiceType,
                    }));
            await AddAsync("client", accounts, "Client",
                context.Clients.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.ClientId,
                        Label = x.ClientName,
                        Key = x.ClientCode,
                        Detail = x.ClientCode,
                    }));
            await AddAsync("vendor", accounts, "Vendor",
                context.Vendors.AsNoTracking().Where(x => x.IsActive)
                    .Select(x => new Candidate
                    {
                        Id = x.VendorId,
                        Label = x.VendorName,
                        Key = x.VendorCode,
                        Detail = x.VendorCode,
                    }), "Index", x => new { recordId = x.Id });
            await AddAsync("purchase-order", accounts, "PurchaseOrder",
                context.PurchaseOrders.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.PurchaseOrderId,
                        Label = x.OrderNumber,
                        Key = x.OrderTitle,
                        Detail = x.OrderTitle + " ? " + x.Status,
                    }));
            await AddAsync("payment-receipt", accounts, "PaymentReceipt",
                context.PaymentReceipts.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.PaymentReceiptId,
                        Label = x.ReceiptNo,
                        Key = x.ReferenceNo,
                        Detail = null,
                    }));
            await AddAsync("advance-receipt", accounts, "AdvanceReceipt",
                context.AdvanceReceipts.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.AdvanceReceiptId,
                        Label = x.AdvanceReceiptNo,
                        Key = x.AdvanceReceiptNo,
                        Detail = null,
                    }), "Index", x => new { recordId = x.Id });
            await AddAsync("credit-note", accounts, "CreditNote",
                context.CreditNotes.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.CreditNoteId,
                        Label = x.CreditNoteNo,
                        Key = x.CreditNoteNo,
                        Detail = null,
                    }), "Index", x => new { recordId = x.Id });
            await AddAsync("debit-note", accounts, "DebitNote",
                context.DebitNotes.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.DebitNoteId,
                        Label = x.DebitNoteNo,
                        Key = x.DebitNoteNo,
                        Detail = null,
                    }), "Index", x => new { recordId = x.Id });
            await AddAsync("vendor-payment", accounts, "VendorPayment",
                context.VendorPayments.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.VendorPaymentId,
                        Label = x.PaymentNo,
                        Key = x.PaymentNo,
                        Detail = null,
                    }), "Index", x => new { recordId = x.Id });
            await AddAsync("proposal", accounts, "Proposal",
                context.Proposals.AsNoTracking().Where(x => x.IsActive)
                    .Select(x => new Candidate
                    {
                        Id = x.ProposalId,
                        Label = x.ProposalNumber,
                        Key = x.ProposalTitle,
                        Detail = x.ProposalTitle + " ? " + x.Status,
                    }));
            await AddAsync("proposal-template", accounts, "ProposalTemplate",
                context.ProposalTemplates.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.ProposalTemplateId,
                        Label = x.TemplateName,
                        Key = null,
                        Detail = null,
                    }));
            await AddAsync("audit-document", accounts, "FinancialAuditDocument",
                auditDocuments.FinancialAuditDocuments.AsNoTracking().Where(x => x.IsActive)
                    .Select(x => new Candidate
                    {
                        Id = x.FinancialAuditDocumentId,
                        Label = x.FileName,
                        Key = null,
                        Detail = null,
                    }));
            await AddAsync("notice", accounts, "Notice",
                notices.Notices.AsNoTracking().Where(x => x.IsActive)
                    .Select(x => new Candidate
                    {
                        Id = x.NoticeId,
                        Label = x.Subject,
                        Key = x.NoticeNumber,
                        Detail = x.Status,
                    }));
            await AddAsync("asset", accounts, "OfficeAsset",
                context.OfficeAssets.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.OfficeAssetId,
                        Label = x.AssetName,
                        Key = x.AssetCode,
                        Detail = x.AssetCode,
                    }));
        }

        if (admin || hr || master)
        {
            await AddAsync("company-document", accounts, "CompanyDocument",
                companyDocuments.CompanyDocuments.AsNoTracking().Where(x => x.IsActive)
                    .Select(x => new Candidate
                    {
                        Id = x.CompanyDocumentId,
                        Label = x.DocumentName,
                        Key = x.DocumentNumber,
                        Detail = x.DocumentNumber,
                    }));
        }

        if (admin || user.IsInRole("Sales"))
        {
            await AddAsync("client-communication", accounts, "ClientCommunication",
                context.ClientCommunications.AsNoTracking()
                    .Select(x => new Candidate
                    {
                        Id = x.Id,
                        Label = x.Subject,
                        Key = null,
                        Detail = x.Status,
                    }));
        }

        if (admin || hr)
        {
            await AddAsync("letter", administration, "Letter",
                context.Letters.AsNoTracking().Where(x => x.IsActive)
                    .Select(x => new Candidate
                    {
                        Id = x.Id,
                        Label = x.LetterNumber,
                        Key = x.LetterNumber,
                        Detail = x.LetterType,
                    }));
            await AddAsync("salary-advance", administration, "SalaryAdvance",
                context.SalaryAdvances.AsNoTracking().Where(x => x.Employee != null)
                    .Select(x => new Candidate
                    {
                        Id = x.SalaryAdvanceId,
                        Label = x.Employee!.EmployeeCode ?? (x.Employee.FirstName + " " + x.Employee.LastName),
                        Key = x.Employee.FirstName + " " + x.Employee.LastName,
                        Detail = null,
                    }), "Index", x => new { recordId = x.Id });
            await AddAsync("settlement", administration, "FullAndFinalSettlement",
                context.FullAndFinalSettlements.AsNoTracking().Where(x => x.Employee != null)
                    .Select(x => new Candidate
                    {
                        Id = x.FullAndFinalSettlementId,
                        Label = x.Employee!.EmployeeCode ?? (x.Employee.FirstName + " " + x.Employee.LastName),
                        Key = x.Employee.FirstName + " " + x.Employee.LastName,
                        Detail = null,
                    }), "Index", x => new { recordId = x.Id });
            var batches = context.SalaryPaymentBatches.AsNoTracking();
            if (DateTime.TryParseExact(term, new[] { "MMM yyyy", "MMMM yyyy", "yyyy-MM" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var period))
            {
                await AddAsync("payment-batch", administration, "SalaryPaymentBatch",
                    batches.Where(x => x.Month == period.Month && x.Year == period.Year)
                        .Select(x => new Candidate
                        {
                            Id = x.SalaryPaymentBatchId,
                            Label = term,
                            Key = null,
                            Detail = x.TransactionReference,
                        }),
                    "Index", x => new { recordId = x.Id });
            }
            else
            {
                await AddAsync("payment-batch", administration, "SalaryPaymentBatch",
                    batches.Where(x => x.TransactionReference != null)
                        .Select(x => new Candidate
                        {
                            Id = x.SalaryPaymentBatchId,
                            Label = x.TransactionReference!,
                            Key = null,
                        }),
                    "Index", x => new { recordId = x.Id });
            }
        }

        if (admin || master || employee)
        {
            var vouchers = context.ExpenseVouchers.AsNoTracking();
            if (admin || master || user.IsInRole("Finance"))
            {
                await AddAsync("expense-voucher", accounts, "ExpenseVoucher",
                    vouchers
                        .Select(x => new Candidate
                        {
                            Id = x.ExpenseVoucherId,
                            Label = x.VoucherNumber,
                            Key = x.InvoiceNumber,
                            Detail = x.Status,
                        }));
            }

            if (!string.IsNullOrEmpty(userId))
            {
                await AddAsync("my-expense-voucher", workspace, "ExpenseVoucher",
                    vouchers.Where(x => x.CreatedByUserId == userId)
                        .Select(x => new Candidate
                        {
                            Id = x.ExpenseVoucherId,
                            Label = x.VoucherNumber,
                            Key = x.InvoiceNumber,
                            Detail = x.Status,
                        }));
            }
        }

        if (Wants("risk", projects) || Wants("meeting", projects)
            || Wants("project-communication", projects) || Wants("task-update", projects)
            || Wants("project-flow", projects))
        {
            var visibleProjects = await projectAccess.ApplyProjectFilterAsync(user, context.Projects.AsNoTracking());
            var visibleProjectIds = visibleProjects.Select(x => x.Id);
            await AddAsync("risk", projects, "Risk",
                context.ProjectRisks.AsNoTracking().Where(x => visibleProjectIds.Contains(x.ProjectId))
                    .Select(x => new Candidate
                    {
                        Id = x.Id,
                        Label = x.RiskTitle,
                        Key = null,
                        Detail = x.Project!.ProjectName,
                    }));
            await AddAsync("meeting", projects, "MOM",
                context.ProjectMeetings.AsNoTracking().Where(x => visibleProjectIds.Contains(x.ProjectId))
                    .Select(x => new Candidate
                    {
                        Id = x.Id,
                        Label = x.MeetingTitle,
                        Key = null,
                        Detail = x.Project!.ProjectName,
                    }));
            await AddAsync("project-communication", projects, "ProjectCommunication",
                context.ProjectCommunications.AsNoTracking().Where(x => visibleProjectIds.Contains(x.ProjectId))
                    .Select(x => new Candidate
                    {
                        Id = x.Id,
                        Label = x.Subject,
                        Key = null,
                        Detail = x.Project!.ProjectName,
                    }));
            await AddAsync("task-update", projects, "TaskTracker",
                context.ProjectTaskProgresses.AsNoTracking().Where(x => x.ProjectTask != null && visibleProjectIds.Contains(x.ProjectTask.ProjectId))
                    .Select(x => new Candidate
                    {
                        Id = x.Id,
                        Label = x.ProjectTask!.TaskTitle,
                        Key = x.ProjectTask.TaskCode,
                        Detail = x.ProjectTask.TaskCode,
                    }));
            if (Wants("project-flow", projects))
            {
                var managedProjects = context.Projects.AsNoTracking();
                if (!admin && !hr && !master)
                    managedProjects = managedProjects.Where(x => ownsEmployee.Contains(x.ProjectManagerId));

                var managedProjectIds = managedProjects.Select(x => x.Id);
                await AddAsync("project-flow", projects, "ProjectFlow",
                    context.ProjectFlows.AsNoTracking().Where(x => managedProjectIds.Contains(x.ProjectId))
                        .Select(x => new Candidate
                        {
                            Id = x.Id,
                            Label = x.StageName,
                            Key = null,
                            Detail = x.Project!.ProjectName,
                        }));
            }
        }

        // A bare ISO date can locate dated records without an employee prefix.
        if (DateOnly.TryParseExact(term, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            var day = date.ToDateTime(TimeOnly.MinValue);
            var reports = workReports.DailyWorkReports.AsNoTracking().Where(x => x.ReportDate.Date == day);
            if (admin || hr || master)
            {
                await AddAsync("work-report", administration, "DailyWorkReport",
                    reports
                        .Select(x => new Candidate
                        {
                            Id = x.DailyWorkReportId,
                            Label = term,
                            Key = null,
                            Detail = x.Employee == null ? null : x.Employee.EmployeeCode,
                        }));
            }

            if (!string.IsNullOrEmpty(userId))
            {
                await AddAsync("my-work-report", workspace, "DailyWorkReport",
                    reports.Where(x => x.Employee != null && x.Employee.ApplicationUserId == userId)
                        .Select(x => new Candidate
                        {
                            Id = x.DailyWorkReportId,
                            Label = term,
                            Key = null,
                            Detail = null,
                        }));
                await AddAsync("my-off-day-work", workspace, "OffDayWork",
                    context.OffDayWorkRequests.AsNoTracking().Where(x => ownsEmployee.Contains(x.EmployeeId) && x.WorkDate.Date == day)
                        .Select(x => new Candidate
                        {
                            Id = x.Id,
                            Label = term,
                            Key = null,
                            Detail = x.Status,
                        }), "Index", x => new { recordId = x.Id });
            }

            if (admin || hr || master)
            {
                await AddAsync("off-day-work", administration, "OffDayWork",
                    context.OffDayWorkRequests.AsNoTracking().Where(x => x.WorkDate.Date == day)
                        .Select(x => new Candidate
                        {
                            Id = x.Id,
                            Label = term,
                            Key = null,
                            Detail = x.Employee == null ? x.Status : x.Employee.EmployeeCode + " ? " + x.Status,
                        }),
                    "Manage", x => new { recordId = x.Id });
            }

            var credits = context.CompOffCredits.AsNoTracking().Where(x => x.WorkedDate.Date == day);
            if (admin || hr)
            {
                await AddAsync("comp-off", administration, "CompOffCredit",
                    credits
                        .Select(x => new Candidate
                        {
                            Id = x.Id,
                            Label = term,
                            Key = null,
                            Detail = x.Employee == null ? x.Status : x.Employee.EmployeeCode + " ? " + x.Status,
                        }), "Index", x => new { recordId = x.Id });
            }

            if ((admin || hr || employee || master) && !string.IsNullOrEmpty(userId))
            {
                await AddAsync("my-comp-off", workspace, "CompOffCredit",
                    credits.Where(x => ownsEmployee.Contains(x.EmployeeId))
                        .Select(x => new Candidate
                        {
                            Id = x.Id,
                            Label = term,
                            Key = null,
                            Detail = x.Status,
                        }), "Index", x => new { mine = true, recordId = x.Id });
            }
        }

        return (matches, isPartial);
    }
}
