namespace OpenRevenue.Domain.Identity;

public static class Roles
{
    public const string Admin = "Admin";
    public const string SalesRep = "SalesRep";
    public const string Finance = "Finance";
    public const string Customer = "Customer";

    public static readonly IReadOnlyList<string> All = [Admin, SalesRep, Finance, Customer];
    public static readonly IReadOnlyList<string> Staff = [Admin, SalesRep, Finance];
}

public static class Policies
{
    /// <summary>Any internal user (Admin, SalesRep, Finance).</summary>
    public const string Staff = "Staff";
    /// <summary>Admin or Finance.</summary>
    public const string Finance = "Finance";
    public const string Admin = "Admin";
    /// <summary>Admin or SalesRep: create, edit and send quotes.</summary>
    public const string Sales = "Sales";
        /// <summary>Customer portal users.</summary>
    public const string Customer = "Customer";
}

public static class AppClaims
{
    public const string TenantId = "tenant_id";
    public const string DisplayName = "name";
    public const string CompanyId = "company_id";
}
