export const ROLES = {
  Admin: 'Admin',
  SalesRep: 'SalesRep',
  Finance: 'Finance',
  Customer: 'Customer',
} as const

export const ROLE_LABELS: Record<string, string> = {
  Admin: 'Administrator',
  SalesRep: 'Sales rep',
  Finance: 'Finance',
  Customer: 'Customer',
}
