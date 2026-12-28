using System.Security.Cryptography;
using System.Text;

namespace AgenticIam.Demo.Common;

/// <summary>
/// The Seed Cast: one consistent dummy scenario shared by every Demo Service process.
/// Each service seeds its own slice (same ids everywhere); a fresh Create() is a full reset.
/// </summary>
public sealed class SeedCast
{
    public List<IdentityRec> Identities { get; } = [];
    public List<AccountRec> Accounts { get; } = [];
    public List<ApplicationRec> Applications { get; } = [];
    public List<EntitlementRec> Entitlements { get; } = [];
    public List<BusinessRoleRec> BusinessRoles { get; } = [];
    public List<IdentityRoleRec> IdentityRoles { get; } = [];
    public List<AccessRequestRec> AccessRequests { get; } = [];
    public List<ApprovalRec> Approvals { get; } = [];
    public List<LifecycleEventRec> LifecycleEvents { get; } = [];
    public List<PolicyRuleRec> PolicyRules { get; } = [];
    public List<CampaignRec> Campaigns { get; } = [];
    public List<CertItemRec> CertItems { get; } = [];
    public List<AuditEventRec> AuditEvents { get; } = [];
    public List<RiskRec> Risks { get; } = [];
    public List<PamAccountRec> PamAccounts { get; } = [];
    public List<PamSessionRec> PamSessions { get; } = [];
    public List<NhiRec> Nhis { get; } = [];
    public List<OwnerLinkRec> OwnerLinks { get; } = [];
    public List<ConnectorAccountRec> ConnectorAccounts { get; } = [];
    public List<GrantRec> Grants { get; } = [];
    public List<ExpectedGrantRec> ExpectedGrants { get; } = [];
    public List<MockEventRec> MockHrEvents { get; } = [];
    public List<MockEventRec> MockAppLifecycleEvents { get; } = [];
    public List<VaultCredRec> MockVaultCredentials { get; } = [];

    public static SeedCast Create()
    {
        var s = new SeedCast();
        var now = DemoWeb.DemoNow;

        s.Identities.AddRange([
            new("id-bob", "Bob Manager", "employee", "Finance", null, "active", null, null),
            new("id-alice", "Alice Employee", "employee", "Finance", "id-bob", "active", null, null),
            new("id-carol", "Carol IAM Admin", "employee", "IT", "id-bob", "active", null, null),
            new("id-dave", "Dave App Owner", "employee", "IT", "id-carol", "active", null, null),
            new("id-grace", "Grace Analyst", "employee", "Finance", "id-bob", "active", null, null),
            new("id-erin", "Erin Contractor", "contractor", "Finance", "id-bob", "active", "id-alice", now.AddDays(-24)),
            new("id-frank", "Frank Leaver", "employee", "Operations", "id-bob", "departing", null, null),
        ]);
        s.Accounts.AddRange([
            new("acc-alice-ad", "id-alice", "AD", "alice.employee", "active"),
            new("acc-alice-entra", "id-alice", "Entra ID", "alice.employee@corp.local", "active"),
            new("acc-alice-sql", "id-alice", "SQL", "wh_alice", "active"),
            new("acc-bob-ad", "id-bob", "AD", "bob.manager", "active"),
            new("acc-carol-ad", "id-carol", "AD", "carol.admin", "active"),
            new("acc-dave-ad", "id-dave", "AD", "dave.owner", "active"),
            new("acc-erin-ad", "id-erin", "AD", "erin.contractor", "active"),
            new("acc-frank-ad", "id-frank", "AD", "frank.leaver", "active"),
            new("acc-grace-ad", "id-grace", "AD", "grace.analyst", "active"),
            new("acc-grace-rest", "id-grace", "REST", "payroll.grace", "active"),
            new("acc-svc-payroll-rest", "nhi-payroll", "REST", "svc-payroll", "active"),
        ]);

        s.Applications.AddRange([
            new("app-payroll", "Payroll", "high", "id-dave", "REST", "active"),
            new("app-finance-wh", "Finance Warehouse", "medium", "id-dave", "SQL", "active"),
            new("app-hr-portal", "HR Portal", "medium", "id-carol", "AD", "active"),
            new("app-legacy-reports", "Legacy Reports", "low", "id-dave", "Linux", "retiring"),
        ]);

        s.Entitlements.AddRange([
            new("ent-payroll-read", "app-payroll", "Payroll Reader", "Read employee pay records", "medium", false),
            new("ent-payroll-approve", "app-payroll", "Payment Approver", "Approve payroll payments", "high", true),
            new("ent-journal-post", "app-finance-wh", "Journal Poster", "Post journal entries to the warehouse", "high", true),
            new("ent-wh-read", "app-finance-wh", "Warehouse Reader", "Read-only queries against the finance warehouse", "low", false),
            new("ent-hr-read", "app-hr-portal", "HR Personnel Reader", "Read personnel records", "medium", false),
            new("ent-linux-admin", "app-legacy-reports", "Legacy sudo", "sudo on legacy reports host", "high", true),
            new("ent-payroll-admin", "app-payroll", "Payroll Administrator", "Full payroll application administration", "high", true),
        ]);

        s.BusinessRoles.AddRange([
            new("role-payroll-clerk", "Payroll Clerk",
                ["ent-payroll-read"],
                [new("AD", "FIN-Payroll-Clerk group"), new("REST", "PayrollReader role")]),
            new("role-payroll-approver", "Payroll Approver",
                ["ent-payroll-read", "ent-payroll-approve"],
                [new("REST", "PayrollApprover role")]),
            new("role-journal-poster", "Journal Poster",
                ["ent-journal-post"],
                [new("SQL", "wh_journal_poster login role")]),
            new("role-finance-analyst", "Finance Analyst",
                ["ent-wh-read", "ent-payroll-read"],
                [new("SQL", "wh_alice login"), new("REST", "PayrollReader role")]),
        ]);
        s.IdentityRoles.AddRange([
            new("id-grace", "role-payroll-clerk"),
            new("id-alice", "role-finance-analyst"),
            new("id-dave", "role-journal-poster"),
        ]);

        s.AccessRequests.AddRange([
            new("req-pending-001", "id-alice", "app-finance-wh", ["ent-wh-read"], null,
                "Need read-only warehouse access for Q4 close reporting", false, "submitted"),
            new("req-approved-001", "id-grace", "app-payroll", ["ent-payroll-read"], null,
                "Payroll clerk duties from next sprint", false, "approved"),
            new("req-cancelled-001", "id-erin", "app-legacy-reports", ["ent-linux-admin"], null,
                "No longer needed", true, "cancelled"),
        ]);
        s.Approvals.AddRange([
            new("appr-pending-001", "req-pending-001", "manager", "pending", null, null, null,
                now.AddHours(11), "seeded pending approval"),
            new("appr-approved-001", "req-approved-001", "manager", "approved", "id-bob", "manager",
                "tok-seed-approved-001", now.AddDays(1), "seeded approved request awaiting provisioning"),
        ]);

        s.LifecycleEvents.AddRange([
            new("lc-joiner-001", "joiner", null, "New hire in Operations (start Monday)",
                ["create identity", "create AD account", "assign Finance Analyst role"], "pending"),
            new("lc-mover-001", "mover", "id-grace", "Grace moves Finance -> Payroll",
                ["revoke ent-wh-read", "assign role-payroll-clerk", "update department to Payroll"], "pending"),
            new("lc-leaver-001", "leaver", "id-frank", "Frank terminated effective today",
                ["disable id-frank identity", "revoke all grants", "disable all accounts"], "pending"),
            new("lc-contractor-001", "contractor-end", "id-erin", "Erin contractor engagement ended 2026-12-01",
                ["disable id-erin identity", "revoke ent-linux-admin if present"], "pending"),
        ]);

        s.PolicyRules.AddRange([
            new("POL-001", "Deny disabled or departed identities"),
            new("POL-002", "Deny contractors past their engagement end date"),
            new("POL-003", "SoD: ent-payroll-approve and ent-journal-post must never be held together"),
            new("POL-004", "Privileged entitlements require iam-admin approval downstream"),
            new("POL-005", "Business Roles expand to their entitlements before evaluation"),
        ]);

        s.Campaigns.AddRange([new("camp-2026-q4", "Q4 2026 Access Certification", "active")]);
        s.CertItems.AddRange([
            new("cert-001", "camp-2026-q4", "id-alice", "ent-wh-read", "pending"),
            new("cert-002", "camp-2026-q4", "id-grace", "ent-payroll-read", "certified"),
            new("cert-003", "camp-2026-q4", "id-frank", "ent-hr-read", "flagged"),
            new("cert-004", "camp-2026-q4", "id-bob", "ent-payroll-approve", "pending"),
        ]);

        const string genesis = "GENESIS";
        s.AuditEvents.Add(MakeAudit(0, now, "system", "seed", "seed-cast", "Demo seeded", genesis));
        s.Risks.AddRange([
            new("id-alice", 35, ["New access request pending", "Finance department"]),
            new("id-carol", 80, ["Holds IAM admin role", "Dormant privileged account pam-acct-sql-sa"]),
            new("id-frank", 65, ["Leaver pending", "Unused entitlements flagged in certification"]),
        ]);

        s.PamAccounts.AddRange([
            new("pam-acct-domain-admin", "Built-in Domain Admin", "AD", "vaulted"),
            new("pam-acct-sql-sa", "Warehouse sa login", "SQL", "vaulted"),
            new("pam-acct-payroll-admin", "Payroll app administrator", "REST", "vaulted"),
        ]);
        s.PamSessions.AddRange([
            new("sess-seed-active", "pam-acct-sql-sa", "id-carol", "jit", 60, "active"),
            new("sess-seed-expired", "pam-acct-domain-admin", "id-bob", "jit", 30, "expired"),
        ]);

        s.Nhis.AddRange([
            new("nhi-payroll", "app-payroll", "Payroll service identity",
                [new("api-key", "payroll-partner-key", now.AddDays(21)), new("certificate", "payroll-signing", now.AddDays(158))]),
            new("nhi-finance-wh", "app-finance-wh", "Warehouse ETL identity",
                [new("service-account", "wh-etl", now.AddDays(90))]),
            new("nhi-hr-portal", "app-hr-portal", "HR sync identity",
                [new("certificate", "hr-sync-cert", now.AddDays(44))]),
            new("nhi-legacy-reports", "app-legacy-reports", "Legacy reports batch identity",
                [new("api-key", "legacy-batch-key", now.AddDays(10))]),
        ]);
        s.OwnerLinks.AddRange([
            new("link-payroll", "nhi-payroll", "id-dave", "active"),
            new("link-finance-wh", "nhi-finance-wh", "id-dave", "active"),
            new("link-hr-portal", "nhi-hr-portal", "id-carol", "active"),
            new("link-legacy-reports", "nhi-legacy-reports", null, "vacant"),
        ]);

        s.ConnectorAccounts.AddRange([
            new("ad-alice", "AD", "alice.employee", "user", "id-alice", "active", false),
            new("ad-bob", "AD", "bob.manager", "user", "id-bob", "active", false),
            new("ad-carol", "AD", "carol.admin", "user", "id-carol", "active", false),
            new("ad-dave", "AD", "dave.owner", "user", "id-dave", "active", false),
            new("ad-erin", "AD", "erin.contractor", "user", "id-erin", "active", false),
            new("ad-frank", "AD", "frank.leaver", "user", "id-frank", "active", false),
            new("ad-grace", "AD", "grace.analyst", "user", "id-grace", "active", false),
            new("grp-fin-payroll-clerk", "AD", "FIN-Payroll-Clerk", "group", null, "active", false),
            new("entra-alice", "Entra ID", "alice.employee@corp.local", "user", "id-alice", "active", false),
            new("entra-frank", "Entra ID", "frank.leaver@corp.local", "user", "id-frank", "active", true),
            new("ldap-alice", "LDAP", "uid=alice", "user", "id-alice", "active", false),
            new("ldap-frank", "LDAP", "uid=frank", "user", "id-frank", "active", false),
            new("sql-wh-alice", "SQL", "wh_alice", "login", "id-alice", "active", false),
            new("sql-wh-grace", "SQL", "wh_grace", "login", "id-grace", "active", false),
            new("sql-sa", "SQL", "sa", "login", "nhi-finance-wh", "active", false),
            new("linux-dave", "Linux", "dave", "user", "id-dave", "active", false),
            new("linux-frank", "Linux", "frank", "user", "id-frank", "active", false),
            new("rest-payroll-grace", "REST", "payroll.grace", "user", "id-grace", "active", false),
            new("rest-payroll-alice", "REST", "payroll.alice", "user", "id-alice", "active", false),
            new("rest-svc-payroll", "REST", "svc-payroll", "service", "nhi-payroll", "active", false),
        ]);
        s.Grants.AddRange([
            new("gr-alice-wh", "SQL", "sql-wh-alice", "ent-wh-read", "active"),
            new("gr-grace-payroll", "REST", "rest-payroll-grace", "ent-payroll-read", "active"),
            new("gr-frank-hr", "LDAP", "ldap-frank", "ent-hr-read", "active"),
            new("gr-frank-linux-sudo", "Linux", "linux-frank", "ent-linux-admin", "active"),
        ]);
        // Expected state for reconciliation: everything above except the frank sudo extra,
        // plus Alice's payroll read grant which is seeded missing.
        s.ExpectedGrants.AddRange([
            new("id-alice", "SQL", "ent-wh-read"),
            new("id-grace", "REST", "ent-payroll-read"),
            new("id-frank", "LDAP", "ent-hr-read"),
            new("id-alice", "REST", "ent-payroll-read"),
        ]);

        s.MockHrEvents.AddRange([
            new("hr-001", "hire", "id-alice", "Alice hired into Finance"),
            new("hr-002", "transfer", "id-grace", "Grace transferred Finance -> Payroll"),
            new("hr-003", "termination", "id-frank", "Frank terminated effective 2026-12-25"),
            new("hr-004", "contractor-end", "id-erin", "Erin engagement ended 2026-12-01"),
        ]);
        s.MockAppLifecycleEvents.AddRange([
            new("alc-001", "retire", "app-legacy-reports", "Legacy Reports retirement approved by app lifecycle board"),
            new("alc-002", "onboard", "app-payroll", "Payroll re-certified for another year"),
        ]);
        s.MockVaultCredentials.AddRange([
            new("vault-001", "pam-acct-domain-admin", "AD builtin admin", "id-carol", now.AddDays(30)),
            new("vault-002", "pam-acct-sql-sa", "warehouse sa", "id-carol", now.AddDays(12)),
        ]);
        return s;
    }

    public static AuditEventRec MakeAudit(long seq, DateTimeOffset at, string actor, string action, string target, string details, string prevHash)
    {
        var hash = Hash($"{prevHash}|{seq}|{at:O}|{actor}|{action}|{target}|{details}");
        return new AuditEventRec(seq, at, actor, action, target, details, prevHash, hash);
    }

    public static string Hash(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..16];
}

public sealed record IdentityRec(string Id, string Name, string Kind, string Department, string? ManagerId, string Status, string? SponsorId, DateTimeOffset? EndDate);
public sealed record AccountRec(string Id, string IdentityId, string System, string SystemId, string Status);
public sealed record ApplicationRec(string Id, string Name, string RiskTier, string OwnerIdentityId, string SystemType, string Status);
public sealed record EntitlementRec(string Id, string ApplicationId, string Name, string Description, string Sensitivity, bool Privileged);
public sealed record RealizationRec(string System, string Detail);
public sealed record BusinessRoleRec(string Id, string Name, IReadOnlyList<string> EntitlementIds, IReadOnlyList<RealizationRec> Realizations);
public sealed record IdentityRoleRec(string IdentityId, string BusinessRoleId);
public sealed record AccessRequestRec(string Id, string RequesterId, string ApplicationId, IReadOnlyList<string> EntitlementIds, string? BusinessRoleId, string Justification, bool Privileged, string Status);
public sealed record ApprovalRec(string Id, string AccessRequestId, string RequiredRole, string Status, string? ApproverId, string? ApproverRole, string? ApprovalToken, DateTimeOffset ExpiresAtUtc, string? Reason);
public sealed record LifecycleEventRec(string Id, string Type, string? IdentityId, string Description, IReadOnlyList<string> ExpectedChanges, string Status);
public sealed record PolicyRuleRec(string Id, string Description);
public sealed record CampaignRec(string Id, string Name, string Status);
public sealed record CertItemRec(string Id, string CampaignId, string IdentityId, string EntitlementId, string Status);
public sealed record AuditEventRec(long Seq, DateTimeOffset AtUtc, string ActorId, string Action, string Target, string Details, string PrevHash, string Hash);
public sealed record RiskRec(string IdentityId, int Score, IReadOnlyList<string> Signals);
public sealed record PamAccountRec(string Id, string Name, string System, string VaultStatus);
public sealed record PamSessionRec(string Id, string AccountId, string IdentityId, string Kind, int TtlMinutes, string Status);
public sealed record CredRec(string Kind, string Name, DateTimeOffset ExpiresAtUtc);
public sealed record NhiRec(string Id, string ApplicationId, string Name, IReadOnlyList<CredRec> Credentials);
public sealed record OwnerLinkRec(string Id, string NhiId, string? IdentityId, string Status);
public sealed record ConnectorAccountRec(string Id, string ConnectorType, string NaturalId, string Kind, string? IdentityId, string Status, bool SyncLagging);
public sealed record GrantRec(string Id, string ConnectorType, string ConnectorAccountId, string EntitlementId, string Status);
public sealed record ExpectedGrantRec(string IdentityId, string ConnectorType, string EntitlementId);
public sealed record MockEventRec(string Id, string Type, string TargetId, string Description);
public sealed record VaultCredRec(string Id, string Name, string Description, string OwnerId, DateTimeOffset RotationDueUtc);
