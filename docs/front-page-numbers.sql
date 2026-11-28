/*
  Front-page numbers for systematikken.dk from the Tid til Børn database, as ONE result: one row per number.
  Run the whole file at once in the Azure portal Query editor. Read-only. No CPR numbers or names come out.

  Rules (same as legacy-numbers.sql):
  - Test institutions (name starts with "TTB") are left out.
  - An institution counts when it has children or a waiting list and used the system for at least a month
    (so a trial like Eventyrhuset in 2019, used for less than a month, is left out).
  - "GL. Skt. Klemens …" and "Skt. Klemens …" are one institution.
  - An institution that stopped never ended its children, so a child counts only up to the institution's last activity.
  - Dates after today are typos in the old data and are ignored.
*/

DECLARE @Today date = CAST(GETDATE() AS date);

DECLARE @Inst TABLE (TenantID int PRIMARY KEY, Institution nvarchar(400), FirstActivity date, LastActivity date, MonthsSent int, IsReal bit);

INSERT INTO @Inst
SELECT  t.TenantID,
        CASE WHEN t.Name LIKE 'GL. %' THEN LTRIM(SUBSTRING(t.Name, 4, 400)) ELSE t.Name END,
        f.FirstActivity, l.LastActivity, ISNULL(cl.Months, 0),
        CASE WHEN t.Name NOT LIKE 'TTB%' AND (c.Started > 0 OR ISNULL(w.Applicants, 0) > 0)
                  AND DATEDIFF(day, f.FirstActivity, l.LastActivity) >= 31 THEN 1 ELSE 0 END
FROM    dbo.Tenant t
OUTER APPLY (SELECT COUNT(CASE WHEN ch.StartDate <= @Today THEN 1 END) AS Started,
                    CAST(MAX(CASE WHEN ISNULL(ch.UpdatedTimestamp, ch.CreatedTimestamp) <= @Today
                                  THEN ISNULL(ch.UpdatedTimestamp, ch.CreatedTimestamp) END) AS date) AS LastChange
             FROM dbo.Child ch WHERE ch.TenantID = t.TenantID) c
OUTER APPLY (SELECT COUNT(*) AS Applicants, CAST(MIN(wl.RegistrationDate) AS date) AS FirstRegistered,
                    CAST(MAX(CASE WHEN wl.RegistrationDate <= @Today THEN wl.RegistrationDate END) AS date) AS LastRegistered
             FROM dbo.WaitingListApplicant wl WHERE wl.TenantID = t.TenantID) w
OUTER APPLY (SELECT COUNT(*) AS Months, CAST(MIN(x.PeriodStart) AS date) AS FirstMonth,
                    CAST(MAX(CASE WHEN x.PeriodStart <= @Today THEN x.PeriodStart END) AS date) AS LastMonth
             FROM dbo.ChargeList x WHERE x.Tenant_TenantID = t.TenantID AND x.Status IN (1, 2)) cl
OUTER APPLY (SELECT MIN(d) AS FirstActivity FROM (VALUES (CAST(t.CreatedTimestamp AS date)), (cl.FirstMonth), (w.FirstRegistered)) v(d)) f
OUTER APPLY (SELECT MAX(d) AS LastActivity FROM (VALUES (c.LastChange), (cl.LastMonth), (w.LastRegistered)) v(d) WHERE d <= @Today) l;

-- Children who started, each with the part of their stay while the institution used Tid til Børn.
DECLARE @Stay TABLE (TenantID int, Cpr nvarchar(20), StartDate date, FromDate date, EndDate date);
INSERT INTO @Stay
SELECT c.TenantID, NULLIF(LTRIM(RTRIM(c.PersonalIdNo)), ''), CAST(c.StartDate AS date),
       CASE WHEN c.StartDate > i.FirstActivity THEN CAST(c.StartDate AS date) ELSE i.FirstActivity END,
       CASE WHEN c.EndDate IS NULL OR c.EndDate > i.LastActivity THEN i.LastActivity ELSE CAST(c.EndDate AS date) END
FROM   dbo.Child c JOIN @Inst i ON i.TenantID = c.TenantID AND i.IsReal = 1
WHERE  c.StartDate <= @Today;

-- Charges sent to Betalingsservice by the counted institutions.
DECLARE @Charged TABLE (ChargeId int PRIMARY KEY, PriceToPay decimal(18, 2), AmountPaid decimal(18, 2));
INSERT INTO @Charged
SELECT ch.ChargeId, ch.PriceToPay, ch.AmountPaid
FROM   dbo.Charge ch JOIN dbo.ChargeList cl ON cl.ChargeListId = ch.ChargeList_ChargeListId
JOIN   @Inst i ON i.TenantID = cl.Tenant_TenantID AND i.IsReal = 1
WHERE  cl.Status IN (1, 2) AND ch.ChargeStatus BETWEEN 5 AND 11 AND ch.PriceToPay > 0;

SELECT Number, Value FROM (
    SELECT 1 AS SortOrder, N'Institutions that used Tid til Børn' AS Number,
           CAST((SELECT COUNT(DISTINCT Institution) FROM @Inst WHERE IsReal = 1) AS nvarchar(50)) AS Value
    UNION ALL SELECT 2, N'… of which active in the last 6 months',
           CAST((SELECT COUNT(DISTINCT Institution) FROM @Inst WHERE IsReal = 1 AND LastActivity >= DATEADD(month, -6, @Today)) AS nvarchar(50))
    UNION ALL SELECT 3, N'… of which billed through Betalingsservice',
           CAST((SELECT COUNT(DISTINCT Institution) FROM @Inst WHERE IsReal = 1 AND MonthsSent > 0) AS nvarchar(50))
    UNION ALL SELECT 4, N'First use ever',
           CONVERT(nvarchar(50), (SELECT MIN(FirstActivity) FROM @Inst WHERE IsReal = 1), 23)
    UNION ALL SELECT 5, N'Children who started (each child once, by CPR)',
           CAST((SELECT COUNT(DISTINCT Cpr) FROM @Stay) AS nvarchar(50))
    UNION ALL SELECT 6, N'Children who started (all child records)',
           CAST((SELECT COUNT(*) FROM @Stay) AS nvarchar(50))
    UNION ALL SELECT 7, N'Children on waiting lists (all time)',
           CAST((SELECT COUNT(*) FROM dbo.WaitingListApplicant w JOIN @Inst i ON i.TenantID = w.TenantID AND i.IsReal = 1) AS nvarchar(50))
    UNION ALL SELECT 8, N'Years of childcare while in Tid til Børn',
           CAST(CAST(ISNULL((SELECT SUM(CASE WHEN EndDate > FromDate THEN DATEDIFF(day, FromDate, EndDate) ELSE 0 END) FROM @Stay), 0) / 365.25 AS decimal(10, 0)) AS nvarchar(50))
    UNION ALL SELECT 9, N'Institution-months billed',
           CAST((SELECT SUM(MonthsSent) FROM @Inst WHERE IsReal = 1) AS nvarchar(50))
    UNION ALL SELECT 10, N'Charges sent to Betalingsservice (count)',
           CAST((SELECT COUNT(*) FROM @Charged) AS nvarchar(50))
    UNION ALL SELECT 11, N'Amount charged through Betalingsservice (kr.)',
           FORMAT((SELECT SUM(PriceToPay) FROM @Charged), 'N0', 'da-DK')
    UNION ALL SELECT 12, N'Amount paid, recorded on the charges (kr.)',
           FORMAT((SELECT SUM(AmountPaid) FROM @Charged), 'N0', 'da-DK')
    UNION ALL SELECT 13, N'Amount paid through Betalingsservice, from the bank files (kr.)',
           FORMAT((SELECT SUM(ABS(cp.Amount)) FROM dbo.ChargePosting cp JOIN @Charged c ON c.ChargeId = cp.Charge_ChargeId
                   WHERE cp.ChargePostingType = 8), 'N0', 'da-DK')
) x
ORDER BY SortOrder;
