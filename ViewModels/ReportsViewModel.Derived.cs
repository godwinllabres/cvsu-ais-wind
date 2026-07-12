using System.Linq;
using CommunityToolkit.Mvvm.Input;
using CvSU.Ais.Contracts;
using CvSU.Ais.Desktop.Services;
using CvSU.Ais.Domain.Funds;

namespace CvSU.Ais.Desktop.ViewModels;

/// <summary>
/// Derived COA presentations computed entirely from the three registry reads the service
/// already serves (RAOD/RBUD, RAPAL, Trial Balance) — no extra endpoint, no invented figures:
///
///  • <b>RAOD/RBUD by object of expenditure</b> — the GAM keeps these per expense class
///    (RAODPS / RAODMOOE / RAODCO / RAODFE, and the RBUD equivalents). The service returns
///    rows already tagged with <see cref="ExpenseClass"/>; here we group them into the
///    sub-registries COA files, each with its own subtotal.
///  • <b>SAAODB (FAR No. 1)</b> — Statement of Appropriations, Allotments, Obligations,
///    Disbursements and Balances. Appropriation comes from RAPAL; allotment / obligation /
///    disbursement from RAOD+RBUD; the balances are derived. Joined on fund-cluster + class.
///  • <b>SCBAA</b> — Statement of Comparison of Budget and Actual Amounts: the same lines
///    framed as budget (appropriation) vs actual (disbursement) with the difference.
///
/// These are presentation-only derivations of audited ledger figures; the service remains the
/// single source of truth (mirrors the web/desktop presentation-only contract).
/// </summary>
public partial class ReportsViewModel
{
    // Display order of the expense classes within a registry (COA's PS → MOOE → FE → CO order).
    private static readonly ExpenseClass[] ClassOrder =
        [ExpenseClass.Ps, ExpenseClass.Mooe, ExpenseClass.Fe, ExpenseClass.Co];

    private static string ClassLabel(ExpenseClass c) => c switch
    {
        ExpenseClass.Ps => "Personnel Services",
        ExpenseClass.Mooe => "Maintenance and Other Operating Expenses",
        ExpenseClass.Fe => "Financial Expenses",
        ExpenseClass.Co => "Capital Outlays",
        _ => c.ToString(),
    };

    // Sub-registry code suffix, e.g. RAODPS / RBUDMOOE.
    private static string ClassSuffix(ExpenseClass c) => c switch
    {
        ExpenseClass.Ps => "PS",
        ExpenseClass.Mooe => "MOOE",
        ExpenseClass.Fe => "FE",
        ExpenseClass.Co => "CO",
        _ => "",
    };

    // ── RAOD / RBUD split by object of expenditure ──────────────────────────────────────────
    public IReadOnlyList<RegistryClassSection> RaodSections =>
        BuildSections("RAOD", BudgetRegistry?.Raod.Lines);

    public IReadOnlyList<RegistryClassSection> RbudSections =>
        BuildSections("RBUD", BudgetRegistry?.Rbud.Lines);

    private static IReadOnlyList<RegistryClassSection> BuildSections(
        string registry, IReadOnlyList<BudgetRegistryRow>? lines)
    {
        if (lines is null || lines.Count == 0) return [];
        var sections = new List<RegistryClassSection>();
        foreach (var cls in ClassOrder)
        {
            var rows = lines.Where(r => r.ExpenseClassValue == cls).ToList();
            if (rows.Count == 0) continue;
            sections.Add(new RegistryClassSection(
                Code: $"{registry}{ClassSuffix(cls)}",
                Title: ClassLabel(cls),
                Lines: rows,
                Allotment: rows.Sum(r => r.Allotment),
                Obligation: rows.Sum(r => r.Obligation),
                Disbursement: rows.Sum(r => r.Disbursement)));
        }
        return sections;
    }

    // ── SAAODB (FAR No. 1) ──────────────────────────────────────────────────────────────────
    // Bust the lazy cache whenever either source property is set (MVVM Toolkit calls these partials).
    partial void OnBudgetRegistryChanged(BudgetRegistryReport? value) => _saaodbCache = null;
    partial void OnRapalChanged(AppropriationAllotmentReport? value) => _saaodbCache = null;

    // Lazy: computed once per BudgetRegistry+Rapal change.
    private IReadOnlyList<SaaodbRow>? _saaodbCache;

    public bool HasSaaodb => Saaodb.Count > 0;

    public IReadOnlyList<SaaodbRow> Saaodb => _saaodbCache ??= ComputeSaaodb();

    private IReadOnlyList<SaaodbRow> ComputeSaaodb()
    {
        var budget = BudgetRegistry;
        if (budget is null) return [];

        var appropByKey = (Rapal?.Lines ?? [])
            .GroupBy(r => Key(r.FundClusterCode, r.ExpenseClassValue))
            .ToDictionary(g => g.Key, g => g.Sum(r => r.Appropriation));

        var classRank = ClassOrder.Select((c, i) => (Suffix: ClassSuffix(c), Rank: i))
            .ToDictionary(x => x.Suffix, x => x.Rank);

        return budget.Raod.Lines.Concat(budget.Rbud.Lines)
            .GroupBy(r => (r.FundClusterCode, r.ExpenseClassValue))
            .Select(g =>
            {
                var key = Key(g.Key.FundClusterCode, g.Key.ExpenseClassValue);
                var appropriation = appropByKey.TryGetValue(key, out var a) ? a : g.Sum(r => r.Allotment);
                return new SaaodbRow(
                    g.Key.FundClusterCode,
                    ClassSuffix(g.Key.ExpenseClassValue),
                    appropriation,
                    g.Sum(r => r.Allotment),
                    g.Sum(r => r.Obligation),
                    g.Sum(r => r.Disbursement));
            })
            .OrderBy(r => r.FundClusterCode)
            .ThenBy(r => classRank.GetValueOrDefault(r.ExpenseClass, int.MaxValue))
            .ToList();
    }

    public SaaodbRow SaaodbTotal => new("", "TOTAL",
        Saaodb.Sum(r => r.Appropriation), Saaodb.Sum(r => r.Allotment),
        Saaodb.Sum(r => r.Obligation), Saaodb.Sum(r => r.Disbursement));

    // ── SCBAA (Statement of Comparison of Budget and Actual Amounts) ─────────────────────────
    public bool HasScbaa => Saaodb.Count > 0;

    public IReadOnlyList<ScbaaRow> Scbaa =>
        [.. Saaodb.Select(r => new ScbaaRow(r.FundClusterCode, r.ExpenseClass, r.Appropriation, r.Disbursement))];

    public ScbaaRow ScbaaTotal => new("", "TOTAL", Scbaa.Sum(r => r.Budget), Scbaa.Sum(r => r.Actual));

    private static string Key(string cluster, ExpenseClass cls) => $"{cluster}|{cls}";

    // ── Printing (COA-formatted HTML → browser print / Save as PDF) ─────────────────────────
    private static string N(decimal d) => d.ToString("N2");

    private static ReportPrinter.Column Txt(string h) => new(h);
    private static ReportPrinter.Column Num(string h) => new(h, Numeric: true);

    [RelayCommand]
    private async Task PrintRaodAsync()
    {
        if (BudgetRegistry is null) return;
        await _printer.PrintAsync("RAOD",
            RegistrySectionsToReports("RAOD",
                "Registry of Allotments, Obligations and Disbursements",
                "Regular Agency Fund · Fund Clusters 01–04",
                RaodSections,
                BudgetRegistry.Raod.Totals).ToArray());
    }

    [RelayCommand]
    private async Task PrintRbudAsync()
    {
        if (BudgetRegistry is null) return;
        await _printer.PrintAsync("RBUD",
            RegistrySectionsToReports("RBUD",
                "Registry of Budget, Utilization and Disbursements",
                "Internally Generated / Business-type Funds · Fund Clusters 05–06",
                RbudSections,
                BudgetRegistry.Rbud.Totals).ToArray());
    }

    // GAM Appendix tags for the RAOD (9x) and RBUD (10x) sub-registries, indexed by suffix.
    private static (string Appendix, string ClassName) RegistryAppendix(string registry, string suffix)
    {
        var (baseNum, letter) = suffix switch
        {
            "PS" => (0, "A"),
            "MOOE" => (1, "B"),
            "FE" => (2, "C"),
            "CO" => (3, "D"),
            _ => (-1, ""),
        };
        var num = registry == "RAOD" ? 9 : 10;
        var appendix = baseNum < 0 ? $"Appendix {num}" : $"Appendix {num}{letter}";
        var className = suffix switch
        {
            "PS" => "PERSONNEL SERVICES",
            "MOOE" => "MAINTENANCE AND OTHER OPERATING EXPENSES",
            "FE" => "FINANCIAL EXPENSES",
            "CO" => "CAPITAL OUTLAYS",
            _ => "",
        };
        return (appendix, className);
    }

    /// <summary>Builds one official GAM registry per expense-class sub-registry (RAODMOOE, …),
    /// matching the Appendix 9/10 layout: appendix tag, the two-line title, the entity/fund-cluster
    /// meta block, and the exact columns — UACS Object Code, Allotments, Obligations, Unobligated
    /// Allotments, Disbursements, and Unpaid Obligations split Due / Not Yet Due and Demandable.</summary>
    private IEnumerable<ReportPrinter.Report> RegistrySectionsToReports(
        string registry, string title, string fundContext,
        IReadOnlyList<RegistryClassSection> sections, BudgetRegistryTotals grand)
    {
        // Exact GAM Appendix 9/10 column set: Date, Reference, UACS Object Code, then the
        // accountability columns ending with the Unpaid Obligations band (Due / Not Yet Due).
        // Date and Reference are per-transaction on the official form; the service aggregates by
        // class, so those cells are left blank (the column is still present for fidelity).
        (string, int)[] groups =
        [
            ("", 1), ("", 1), ("", 1), ("", 1), ("", 1), ("", 1), ("", 1), ("Unpaid Obligations", 2),
        ];
        ReportPrinter.Column[] cols =
        [
            Txt("Date"),
            Txt("Reference"),
            Txt("UACS Object Code"),
            Num("Allotments"),
            Num("Obligations"),
            Num("Unobligated Allotments"),
            Num("Disbursements"),
            Num("Due and Demandable"),
            Num("Not Yet Due and Demandable"),
        ];

        foreach (var s in sections)
        {
            var suffix = s.Code.Replace(registry, "");
            var (appendix, className) = RegistryAppendix(registry, suffix);

            var rows = s.Lines
                .Select(l => new[]
                {
                    "", "",                               // Date, Reference — per-transaction; blank on the aggregate
                    l.ExpenseClass,                       // object-account proxy (class) — service has no per-object split
                    N(l.Allotment), N(l.Obligation), N(l.UnobligatedBalance), N(l.Disbursement),
                    N(l.UnpaidObligation), N(0m),
                })
                .ToList();

            yield return new ReportPrinter.Report(
                Code: "",
                Title: title,
                Subtitle: className,
                FiscalYear: FiscalYear,
                Columns: cols,
                Rows: rows,
                Total: ["", "", "TOTAL", N(s.Allotment), N(s.Obligation), N(s.UnobligatedBalance), N(s.Disbursement), N(s.UnpaidObligation), N(0m)],
                GroupHeaders: groups,
                AppendixLabel: appendix,
                MetaLines:
                [
                    ("Entity Name", "Cavite State University"),
                    ("Fund Cluster", fundContext),
                    ("MFO/PAP", "________________________________"),
                    ("Legal Basis", "General Appropriations Act / Special Budget"),
                    ("Sheet No.", "____"),
                ]);
        }
    }

    [RelayCommand]
    private async Task PrintRapalAsync()
    {
        if (Rapal is null) return;

        // GAM Appendix 8 (RAPAL): per allotment class, Adjusted Appropriations vs Adjusted
        // Allotments, with Unreleased Appropriations as the balance. The service tracks a single
        // (adjusted) appropriation and allotment figure per class — presented in those columns.
        ReportPrinter.Column[] cols =
        [
            Txt("Allotment Class"),
            Num("Adjusted Appropriations"),
            Num("Adjusted Allotments"),
            Num("Unreleased Appropriations"),
        ];
        var rows = Rapal.Lines
            .Select(l => new[] { ClassLabel(l.ExpenseClass), N(l.Appropriation), N(l.Allotment), N(l.UnallottedBalance) })
            .ToList();

        await _printer.PrintAsync("RAPAL", new ReportPrinter.Report(
            Code: "",
            Title: "Registry of Appropriations and Allotments",
            Subtitle: null,
            FiscalYear: FiscalYear,
            Columns: cols,
            Rows: rows,
            Total: ["TOTAL", N(Rapal.TotalAppropriation), N(Rapal.TotalAllotment), N(Rapal.TotalUnallotted)],
            AppendixLabel: "Appendix 8",
            MetaLines:
            [
                ("Entity Name", "Cavite State University"),
                ("Fund Cluster", "01 — Regular Agency Fund"),
                ("Sheet No.", "____"),
            ]));
    }

    // Overload for call sites that have a string suffix (RAPAL/SCBAA rows expose ExpenseClass as string).
    private static string ClassLabel(string suffix) => suffix.ToUpperInvariant() switch
    {
        "PS" => ClassLabel(ExpenseClass.Ps),
        "MOOE" => ClassLabel(ExpenseClass.Mooe),
        "FE" => ClassLabel(ExpenseClass.Fe),
        "CO" => ClassLabel(ExpenseClass.Co),
        _ => suffix,
    };

    [RelayCommand]
    private async Task PrintSaaodbAsync()
    {
        if (!HasSaaodb) return;

        // Column structure mirrors COA FAR No. 1 (SAAODB): UACS/Particulars, then the grouped
        // bands APPROPRIATIONS / ALLOTMENTS / OBLIGATIONS / DISBURSEMENTS / BALANCES /
        // UNPAID OBLIGATIONS. The service tracks a single appropriation/allotment figure (no
        // separate authorized-vs-adjusted, no quarterly split), so within each band we present
        // the columns the data supports and leave the form's other sub-columns out rather than
        // fabricate them. The Unpaid Obligations split (Due / Not Yet Due) is shown with the
        // full unpaid amount under "Due and Demandable" (the service has no aging yet).
        ReportPrinter.Column[] cols =
        [
            Txt("UACS / Particulars"),
            Num("Adjusted Appropriations"),
            Num("Adjusted Total Allotments"),
            Num("Total Obligations"),
            Num("Total Disbursements"),
            Num("Unreleased Appropriations"),
            Num("Unobligated Allotments"),
            Num("Due and Demandable"),
            Num("Not Yet Due and Demandable"),
        ];
        (string, int)[] groups =
        [
            ("", 1),
            ("APPROPRIATIONS", 1),
            ("ALLOTMENTS", 1),
            ("OBLIGATIONS", 1),
            ("DISBURSEMENTS", 1),
            ("BALANCES", 2),
            ("UNPAID OBLIGATIONS", 2),
        ];

        var rows = Saaodb
            .Select(r => new[]
            {
                $"Fund {r.FundClusterCode} · {r.ExpenseClass}",
                N(r.Appropriation), N(r.Allotment), N(r.Obligation), N(r.Disbursement),
                N(r.UnreleasedAppropriation), N(r.UnobligatedAllotment),
                N(r.UnpaidObligation), N(0m),
            })
            .ToList();

        var t = SaaodbTotal;
        await _printer.PrintAsync("SAAODB",
        [
            new ReportPrinter.Report(
                Code: "FAR No. 1",
                Title: "Statement of Appropriations, Allotments, Obligations, Disbursements and Balances (SAAODB)",
                Subtitle: "Current Year Appropriations · By Allotment Class",
                FiscalYear: FiscalYear,
                Columns: cols,
                Rows: rows,
                Total:
                [
                    "TOTAL — Current Appropriations",
                    N(t.Appropriation), N(t.Allotment), N(t.Obligation), N(t.Disbursement),
                    N(t.Appropriation - t.Allotment), N(t.UnobligatedAllotment),
                    N(t.Obligation - t.Disbursement), N(0m),
                ],
                GroupHeaders: groups,
                MetaLines:
                [
                    ("Department", "State Universities and Colleges"),
                    ("Agency", "Cavite State University"),
                    ("Fund Cluster", "01 — Regular Agency Fund"),
                ]),
        ],
        signatories:
        [
            new ReportPrinter.Signatory("Certified Correct", "", "Budget Officer"),
            new ReportPrinter.Signatory("Approved By", "", "Head of Agency"),
        ]);
    }

    [RelayCommand]
    private async Task PrintScbaaAsync()
    {
        if (!HasScbaa) return;
        // PPSAS Statement of Comparison of Budget and Actual Amounts: Final Budget vs Actual on
        // a comparable basis, with the Difference (final budget less actual).
        ReportPrinter.Column[] cols =
            [Txt("Particulars"), Num("Final Budget"), Num("Actual on Comparable Basis"), Num("Difference (Final Budget vs Actual)")];
        var rows = Scbaa
            .Select(r => new[] { ClassLabel(r.ExpenseClass), N(r.Budget), N(r.Actual), N(r.Difference) })
            .ToList();
        var t = ScbaaTotal;
        await _printer.PrintAsync("SCBAA", new ReportPrinter.Report(
            Code: "",
            Title: "Statement of Comparison of Budget and Actual Amounts",
            Subtitle: "Regular Agency Fund",
            FiscalYear: FiscalYear,
            Columns: cols,
            Rows: rows,
            Total: ["TOTAL", N(t.Budget), N(t.Actual), N(t.Difference)],
            MetaLines:
            [
                ("Entity Name", "Cavite State University"),
                ("Fund Cluster", "01 — Regular Agency Fund"),
            ]));
    }

    [RelayCommand]
    private async Task PrintTrialBalanceAsync()
    {
        if (TrialBalance is null) return;
        // COA detailed trial balance: Account Code · Account Title · Debit · Credit.
        ReportPrinter.Column[] cols =
            [Txt("Account Code"), Txt("Account Title"), Num("Debit"), Num("Credit")];
        var rows = TrialBalance.Lines
            .Select(l => new[] { l.Account, RcaTitle(l.Account), N(l.Debit), N(l.Credit) })
            .ToList();
        await _printer.PrintAsync("Trial Balance", new ReportPrinter.Report(
            Code: "",
            Title: "Detailed Pre-Closing Trial Balance",
            Subtitle: "Regular Agency Fund",
            FiscalYear: FiscalYear,
            Columns: cols,
            Rows: rows,
            Total: ["", "TOTAL", N(TrialBalance.TotalDebit), N(TrialBalance.TotalCredit)],
            MetaLines:
            [
                ("Entity Name", "Cavite State University"),
                ("Fund Cluster", "01 — Regular Agency Fund"),
            ]));
    }

    /// <summary>A friendly account title for common RCA object codes (best-effort; falls back to
    /// the major group when the specific code is not mapped).</summary>
    private static string RcaTitle(string account) => account switch
    {
        "10101010" or "1010101000" => "Cash on Hand",
        "10101020" => "Cash in Bank — Local Currency, Current Account",
        "10104040" or "1010404000" => "Cash — Modified Disbursement System (MDS), Regular",
        "10301010" => "Accounts Receivable",
        "20101010" or "2010101000" => "Accounts Payable",
        "30101010" => "Accumulated Surplus/(Deficit)",
        "40301010" => "Subsidy from National Government",
        "40202010" => "School Fees",
        "50101010" => "Salaries and Wages — Regular",
        "50203010" => "Office Supplies Expenses",
        "50204020" => "Electricity Expenses",
        "5020399000" => "Other Maintenance and Operating Expenses",
        _ => account.Length > 0 ? account[0] switch
        {
            '1' => "Asset account",
            '2' => "Liability account",
            '3' => "Equity account",
            '4' => "Revenue account",
            '5' => "Expense account",
            _ => "Account",
        } : "Account",
    };

    // ── Financial statements ────────────────────────────────────────────────────────────────
    public bool HasPosition => FinancialStatements is not null;

    private static readonly (string Label, string Span)[] FsMeta =
    [
        ("Entity Name", "Cavite State University"),
        ("Fund Cluster", "01 — Regular Agency Fund"),
    ];

    private static ReportPrinter.Report FsSection(string code, string title, string? sub, int fy,
        IReadOnlyList<FsLine> lines, string totalLabel, decimal total, bool withMeta = false)
    {
        ReportPrinter.Column[] cols = [Txt("Account Code"), Txt("Account Title"), Num("Amount")];
        var rows = lines.Select(l => new[] { l.Account, RcaTitle(l.Account), N(l.Amount) }).ToList();
        return new ReportPrinter.Report(code, title, sub, fy, cols, rows,
            Total: ["", totalLabel, N(total)],
            MetaLines: withMeta ? FsMeta : null);
    }

    [RelayCommand]
    private async Task PrintFinancialPositionAsync()
    {
        var fs = FinancialStatements;
        if (fs is null) return;
        var p = fs.Position;
        await _printer.PrintAsync("Statement of Financial Position",
        [
            FsSection("", "Statement of Financial Position", "ASSETS", FiscalYear, p.Assets, "Total Assets", p.TotalAssets, withMeta: true),
            FsSection("", "Statement of Financial Position", "LIABILITIES", FiscalYear, p.Liabilities, "Total Liabilities", p.TotalLiabilities),
            FsSection("", "Statement of Financial Position", "NET ASSETS / EQUITY", FiscalYear, p.Equity, "Total Net Assets/Equity", p.TotalEquity),
            new ReportPrinter.Report("", "Statement of Financial Position", "RECAPITULATION", FiscalYear,
                [Txt("Particulars"), Num("Amount")],
                [
                    new[] { "Total Assets", N(p.TotalAssets) },
                    new[] { "Total Liabilities", N(p.TotalLiabilities) },
                    new[] { "Total Net Assets/Equity", N(p.TotalEquity) },
                ],
                Total: ["Total Liabilities and Net Assets/Equity", N(p.TotalLiabilitiesAndEquity)]),
        ]);
    }

    [RelayCommand]
    private async Task PrintFinancialPerformanceAsync()
    {
        var fs = FinancialStatements;
        if (fs is null) return;
        var pf = fs.Performance;
        await _printer.PrintAsync("Statement of Financial Performance",
        [
            FsSection("", "Statement of Financial Performance", "REVENUE", FiscalYear, pf.Revenue, "Total Revenue", pf.TotalRevenue, withMeta: true),
            FsSection("", "Statement of Financial Performance", "LESS: CURRENT OPERATING EXPENSES", FiscalYear, pf.Expenses, "Total Expenses", pf.TotalExpenses),
            new ReportPrinter.Report("", "Statement of Financial Performance", "SURPLUS / (DEFICIT)", FiscalYear,
                [Txt("Particulars"), Num("Amount")],
                [
                    new[] { "Total Revenue", N(pf.TotalRevenue) },
                    new[] { "Total Current Operating Expenses", N(pf.TotalExpenses) },
                ],
                Total: ["Surplus / (Deficit) for the period", N(pf.SurplusDeficit)]),
        ]);
    }

    [RelayCommand]
    private async Task PrintCashFlowsAsync()
    {
        var fs = FinancialStatements;
        if (fs is null) return;
        var cf = fs.CashFlows;
        await _printer.PrintAsync("Statement of Cash Flows",
            FsSection("", "Statement of Cash Flows",
                "Cash and Cash Equivalents — net movement", FiscalYear,
                cf.CashLines, "Net Cash Flow / Ending Cash", cf.NetCashFlow, withMeta: true));
    }

    [RelayCommand]
    private async Task PrintChangesInEquityAsync()
    {
        var fs = FinancialStatements;
        if (fs is null) return;
        var ch = fs.Changes;
        await _printer.PrintAsync("Statement of Changes in Net Assets/Equity",
            new ReportPrinter.Report("", "Statement of Changes in Net Assets/Equity", null, FiscalYear,
                [Txt("Particulars"), Num("Accumulated Surplus/(Deficit)")],
                [
                    new[] { "Balance, beginning", N(ch.BeginningEquity) },
                    new[] { "Add/(Less): Surplus/(Deficit) for the period", N(ch.SurplusDeficit) },
                ],
                Total: ["Balance, ending", N(ch.EndingEquity)],
                MetaLines: FsMeta));
    }

    // ── FAR No. 5 / RROR (revenue) and FAR No. 4 (disbursements) ─────────────────────────────
    [RelayCommand]
    private async Task PrintRevenueAsync()
    {
        if (Revenue is null) return;
        (string, int)[] groups =
        [
            ("", 1), ("By Quarter", 4), ("", 1),
        ];
        ReportPrinter.Column[] cols =
        [
            Txt("Source of Revenue / Account"),
            Num("1st Quarter"), Num("2nd Quarter"), Num("3rd Quarter"), Num("4th Quarter"),
            Num("Total"),
        ];
        var rows = Revenue.Lines
            .Select(r => new[] { RcaTitle(r.Account), N(r.Q1), N(r.Q2), N(r.Q3), N(r.Q4), N(r.Total) })
            .ToList();
        await _printer.PrintAsync("RROR / QRROR",
        [
            new ReportPrinter.Report(
                Code: "FAR No. 5",
                Title: "Quarterly Report of Revenue and Other Receipts (QRROR)",
                Subtitle: "Registry of Revenue and Other Receipts (RROR)",
                FiscalYear: FiscalYear,
                Columns: cols,
                Rows: rows,
                Total: ["TOTAL", N(Revenue.TotalQ1), N(Revenue.TotalQ2), N(Revenue.TotalQ3), N(Revenue.TotalQ4), N(Revenue.GrandTotal)],
                GroupHeaders: groups,
                AppendixLabel: "Appendix 7",
                MetaLines:
                [
                    ("Entity Name", "Cavite State University"),
                    ("Fund Cluster", "01 — Regular Agency Fund"),
                ]),
        ],
        signatories:
        [
            new ReportPrinter.Signatory("Certified Correct", "", "Chief Accountant"),
            new ReportPrinter.Signatory("Approved By", "", "Head of Agency"),
        ]);
    }

    [RelayCommand]
    private async Task PrintMonthlyDisbursementsAsync()
    {
        if (MonthlyDisbursements is null) return;
        var d = MonthlyDisbursements;
        await _printer.PrintCustomAsync("FAR No. 4", BuildFar4Html(d),
        [
            new ReportPrinter.Signatory("Certified Correct", "", "Accountant III"),
            new ReportPrinter.Signatory("Approved By", "", "Head of Agency"),
        ],
        ReportPrinter.PaperSize.LegalLandscape, bodyClass: "far4-page");
    }

    /// <summary>Builds the full FAR No. 4 (Monthly Report of Disbursements) HTML — the official
    /// 27-column form: Current Year Budget (PS/MOOE/FinEx/CO/Total), Prior Year's Budget
    /// (Prior- and Current-Year Accounts Payable sub-bands + sub-totals), Trust Liabilities, and
    /// the Grand Total — followed by the Summary of Disbursement Authorities. Our DV
    /// disbursements are current-year MDS-Checks under the NCA, so they populate those cells and
    /// roll through the totals; columns the service doesn't track are 0.00 (the form lines remain).</summary>
    private string BuildFar4Html(MonthlyDisbursementReport d)
    {
        decimal cyTotal = d.Total;
        // The whole disbursement settled this year is current-year cash via MDS checks.
        var body = new System.Text.StringBuilder();

        // Local helpers — all append to `body` directly to avoid per-row string allocations.
        void Cell(decimal v) => body.Append("<td class=\"num\">").Append(N(v)).Append("</td>");
        void Zeros(int n) { for (var i = 0; i < n; i++) body.Append("<td class=\"num\">0.00</td>"); }

        // 25 number columns total: Current Year (5) + Prior Year's Budget (11) + Trust (4) + Grand Total (5).
        void CyRow(string label, string indent, decimal ps, decimal mooe, decimal fe, decimal co, bool total = false)
        {
            body.Append(total ? "<tr class=\"rowtot\">" : "<tr>")
                .Append("<td class=\"lbl ").Append(indent).Append("\">").Append(label).Append("</td>");
            Cell(ps); Cell(mooe); Cell(fe); Cell(co); Cell(ps + mooe + fe + co);
            Zeros(20);
            body.Append("</tr>");
        }
        void ZeroRow(string label, string indent)
        {
            body.Append("<tr><td class=\"lbl ").Append(indent).Append("\">").Append(label).Append("</td>");
            Zeros(25);
            body.Append("</tr>");
        }

        var reportMonth = new DateOnly(FiscalYear, 12, 1).ToString("MMMM yyyy");

        // On-screen only (hidden when printing): guide the user to the paper this wide form needs.
        body.Append("<div class=\"noprint\" style=\"background:#fff3e0;border:1px solid #ffcc80;color:#a65b00;" +
                    "padding:6px 10px;border-radius:6px;margin-bottom:8px;font-size:11px;font-family:'Segoe UI',Arial,sans-serif;\">" +
                    "Printing tip: in the print dialog choose <b>Paper size: Legal (or Folio)</b>, " +
                    "<b>Orientation: Landscape</b>, and <b>Scale: Fit to page</b> so this form prints on one sheet.</div>");
        body.Append("<div class=\"appendix\">Appendix 23</div>");
        body.Append("<div class=\"report-title\">")
            .Append("<div class=\"code\">FAR No. 4</div>")
            .Append("<div class=\"name\">Monthly Report of Disbursements</div>")
            .Append("<div class=\"ctx\">For the month of ").Append(reportMonth).Append("</div></div>");

        // Official entity meta block (matches the real CvSU form).
        body.Append("<table class=\"meta\"><tbody>")
            .Append("<tr><td class=\"ml\">Department</td><td class=\"mv\">State Universities and Colleges (SUCs)</td></tr>")
            .Append("<tr><td class=\"ml\">Agency/Entity</td><td class=\"mv\">Cavite State University</td></tr>")
            .Append("<tr><td class=\"ml\">Operating Unit</td><td class=\"mv\">&lt; not applicable &gt;</td></tr>")
            .Append("<tr><td class=\"ml\">Organization Code (UACS)</td><td class=\"mv\">08 039 0000000</td></tr>")
            .Append("<tr><td class=\"ml\">Fund Cluster</td><td class=\"mv\">01 — Regular Agency Fund</td></tr>")
            .Append("</tbody></table>")
            .Append("<div class=\"footnote\">(e.g. UACS Fund Cluster: 01-Regular Agency Fund, 02-Foreign Assisted Projects Fund, 03-Special Account-Locally Funded/Domestic Grants Fund, etc.)</div>");

        // ── 3-level header ──
        body.Append("<table class=\"data far4\"><thead>");
        // Row 1: top bands
        body.Append("<tr>")
            .Append("<th rowspan=\"3\" class=\"lbl\">Particulars</th>")
            .Append("<th colspan=\"5\" class=\"grp\">Current Year Budget</th>")
            .Append("<th colspan=\"11\" class=\"grp\">Prior Year's Budget</th>")
            .Append("<th colspan=\"4\" class=\"grp\">Trust Liabilities</th>")
            .Append("<th colspan=\"5\" class=\"grp\">Grand Total</th>")
            .Append("</tr>");
        // Row 2: sub-bands under Prior Year's Budget
        body.Append("<tr>")
            .Append("<th rowspan=\"2\" class=\"num\">PS</th><th rowspan=\"2\" class=\"num\">MOOE</th><th rowspan=\"2\" class=\"num\">FinEx</th><th rowspan=\"2\" class=\"num\">CO</th><th rowspan=\"2\" class=\"num\">TOTAL</th>")
            .Append("<th colspan=\"5\" class=\"sub\">Prior Year's Accounts Payable</th>")
            .Append("<th colspan=\"6\" class=\"sub\">Current Year's Accounts Payable</th>")
            .Append("<th rowspan=\"2\" class=\"num\">PS</th><th rowspan=\"2\" class=\"num\">MOOE</th><th rowspan=\"2\" class=\"num\">CO</th><th rowspan=\"2\" class=\"num\">TOTAL</th>")
            .Append("<th rowspan=\"2\" class=\"num\">PS</th><th rowspan=\"2\" class=\"num\">MOOE</th><th rowspan=\"2\" class=\"num\">FinEx</th><th rowspan=\"2\" class=\"num\">CO</th><th rowspan=\"2\" class=\"num\">TOTAL</th>")
            .Append("</tr>");
        // Row 3: leaf columns under the two Accounts-Payable sub-bands + the PY sub-total / overall sub-total
        body.Append("<tr>")
            .Append("<th class=\"num\">PS</th><th class=\"num\">MOOE</th><th class=\"num\">FinEx</th><th class=\"num\">CO</th><th class=\"num\">Sub-Total</th>")
            .Append("<th class=\"num\">PS</th><th class=\"num\">MOOE</th><th class=\"num\">FinEx</th><th class=\"num\">CO</th><th class=\"num\">Sub-Total</th><th class=\"num\">TOTAL</th>")
            .Append("</tr></thead><tbody>");

        // ── Particulars rows ──
        CyRow("CASH DISBURSEMENTS", "", d.Ps, d.Mooe, d.FinEx, d.Co);
        CyRow("Notice of Cash Allocation (NCA)", "indent1", d.Ps, d.Mooe, d.FinEx, d.Co);
        CyRow("MDS Checks Issued", "indent2", d.Ps, d.Mooe, d.FinEx, d.Co);
        ZeroRow("Advice to Debit Account", "indent2");
        ZeroRow("Notice of Transfer Allocations (NTA)", "indent1");
        ZeroRow("MDS Checks Issued", "indent2");
        ZeroRow("Advice to Debit Account", "indent2");
        ZeroRow("Working Fund for FAPs", "indent1");
        ZeroRow("Cash Disbursement Ceiling (CDC)", "indent1");
        CyRow("TOTAL CASH DISBURSEMENTS", "", d.Ps, d.Mooe, d.FinEx, d.Co, total: true);
        ZeroRow("NON-CASH DISBURSEMENTS", "");
        ZeroRow("Tax Remittance Advices Issued (TRA)", "indent1");
        ZeroRow("Non-Cash Availment Authority (NCAA)", "indent1");
        ZeroRow("Disbursements effected through outright deductions from claims", "indent1");
        ZeroRow("Overpayment of expenses (personnel benefits)", "indent2");
        ZeroRow("Restitution for loss of government property", "indent2");
        ZeroRow("Liquidated damages and similar claims", "indent2");
        ZeroRow("Others (e.g. TEF, BTr-Documentary Stamp Tax, etc.)", "indent2");
        ZeroRow("TOTAL NON-CASH DISBURSEMENTS", "");
        CyRow("GRAND TOTAL", "", d.Ps, d.Mooe, d.FinEx, d.Co, total: true);
        body.Append("</tbody></table>");

        // ── Summary section ──
        void SumRow(string label, decimal cur, bool tot = false)
        {
            body.Append(tot ? "<tr class=\"tot\">" : "<tr>")
                .Append("<td class=\"lbl\">").Append(label).Append("</td>")
                .Append("<td class=\"num\">").Append(N(cur)).Append("</td></tr>");
        }

        body.Append("<div class=\"summary\"><h4>SUMMARY</h4>")
            .Append("<table class=\"summary-t\"><tbody>")
            .Append("<tr><td class=\"lbl\"><b>Particulars</b></td><td class=\"num\"><b>Previous Report</b></td></tr>");
        SumRow("Total Disbursement Authorities Received", cyTotal);
        SumRow("&nbsp;&nbsp;NCA", cyTotal);
        SumRow("&nbsp;&nbsp;NTA", 0);
        SumRow("&nbsp;&nbsp;Working Fund", 0);
        SumRow("&nbsp;&nbsp;TRA", 0);
        SumRow("&nbsp;&nbsp;CDC", 0);
        SumRow("&nbsp;&nbsp;NCAA", 0);
        SumRow("Less: Notice of Transfer of Allocations (NTA) issued", 0);
        SumRow("Total Disbursement Authorities Available", cyTotal, tot: true);
        SumRow("Less: Lapsed NCA", 0);
        SumRow("Less: Disbursements", cyTotal);
        SumRow("Less: Other Non-Cash Disbursements", 0);
        SumRow("Add/Less: Adjustments (e.g. cancelled/staled checks)", 0);
        SumRow("Balance of Disbursement Authorities as at date", 0, tot: true);
        SumRow("Total Disbursements Program", cyTotal);
        SumRow("Less: *Actual Disbursements", cyTotal);
        SumRow("(Over)/Under spending", 0, tot: true);
        body.Append("</tbody></table>")
            .Append("<div class=\"footnote\">Notes: * The use of NTA is discouraged. ** Amounts should tally with the grand total disbursement (column 27).</div>")
            .Append("</div>");

        return body.ToString();
    }
}

/// <summary>One object-of-expenditure sub-registry (e.g. RAODPS) with its lines and subtotal.</summary>
public sealed record RegistryClassSection(
    string Code, string Title, IReadOnlyList<BudgetRegistryRow> Lines,
    decimal Allotment, decimal Obligation, decimal Disbursement)
{
    public decimal UnobligatedBalance => Allotment - Obligation;
    public decimal UnpaidObligation => Obligation - Disbursement;
}

/// <summary>One SAAODB / FAR No. 1 line: appropriation → allotment → obligation → disbursement,
/// with the unreleased / unobligated / unpaid balances COA reports.</summary>
public sealed record SaaodbRow(
    string FundClusterCode, string ExpenseClass,
    decimal Appropriation, decimal Allotment, decimal Obligation, decimal Disbursement)
{
    public decimal UnreleasedAppropriation => Appropriation - Allotment;
    public decimal UnobligatedAllotment => Allotment - Obligation;
    public decimal UnpaidObligation => Obligation - Disbursement;
}

/// <summary>One SCBAA line: budgeted vs actual with the difference (over/under).</summary>
public sealed record ScbaaRow(string FundClusterCode, string ExpenseClass, decimal Budget, decimal Actual)
{
    public decimal Difference => Budget - Actual;
}
