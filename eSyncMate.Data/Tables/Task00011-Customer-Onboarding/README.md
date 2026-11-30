# Task 00011 - Customer Onboarding Engine

eTaskage task #00011. Working branch: `SF-00011` (from `main`).

## Documents
- `Task00011_Development_Plan.html` - the final development plan (open in a browser).
  Online copy: https://claude.ai/artifact/RdUPrGsGwambwteHEFadSY
- Lead's analysis report: https://claude.ai/artifact/MJf8zMZ1yK5iSBvQjgqASj
- Lead's dev plan: https://claude.ai/artifact/Nw2je2jsTPSBSuiUoW4p4q

## Scripts
All SQL scripts of this task go in this folder. None exist yet: implementation starts after the plan is approved.

Naming (sub-task numbers are the lead's):

| File | Purpose |
|---|---|
| `OB_NN_<name>.sql` | Apply. Re-runnable. Starts with `@Apply = 0` (dry run); makes a backup where it changes data. |
| `OB_NN_<name>_Verify.sql` | Read only. Shows whether the change is in place. |
| `OB_NN_<name>_Revert.sql` | Undo, where an undo is possible. |

Rules:
- Run on the dev database first; at the client only through SSMS, dry run first.
- A script never changes a route's Status, schedule or JobID and never deletes live rows.
- No passwords, keys or tokens in any script.
