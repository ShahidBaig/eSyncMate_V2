using eSyncMate.Processor.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using System.Collections.Concurrent;
using System.Data.SqlClient;

namespace eSyncMate.Processor.Provisioning
{
    /// <summary>
    /// Task 00011 [P4-07]: the Developer role - table DeveloperUsers (OB_09), changed ONLY by OB_09_Developer_Grant.sql.
    /// A user is a developer when listed there AND Active. Answers are kept 30 seconds (a removal works within that time).
    /// No table (OB_09 not applied) = nobody is a developer.
    /// </summary>
    public static class DeveloperAccess
    {
        public const string Claim = "isDeveloper";

        private static readonly TimeSpan CacheTime = TimeSpan.FromSeconds(30);
        private static readonly ConcurrentDictionary<string, (bool Is, DateTime Until)> s_Cache = new();

        public static bool IsDeveloper(string connectionString, int userId)
        {
            string l_Key = connectionString.GetHashCode() + ":" + userId;

            if (s_Cache.TryGetValue(l_Key, out var l_Cached) && l_Cached.Until > DateTime.UtcNow)
                return l_Cached.Is;

            bool l_Is;
            using (SqlConnection l_Connection = new SqlConnection(connectionString))
            using (SqlCommand l_Command = new SqlCommand(@"IF OBJECT_ID('dbo.DeveloperUsers') IS NULL SELECT 0
                                                          ELSE SELECT COUNT(*) FROM dbo.DeveloperUsers D JOIN dbo.Users U ON U.Id = D.UserId
                                                               WHERE D.UserId = @id AND U.Status = 'Active'", l_Connection))
            {
                l_Command.Parameters.AddWithValue("@id", userId);
                l_Connection.Open();
                l_Is = Convert.ToInt32(l_Command.ExecuteScalar()) > 0;
            }

            s_Cache[l_Key] = (l_Is, DateTime.UtcNow.Add(CacheTime));
            return l_Is;
        }

        /// <summary>Tests and the grant script's effect: forget the cached answers.</summary>
        public static void ClearCache() => s_Cache.Clear();
    }

    /// <summary>
    /// Task 00011 [P4-07]: only a Developer may call the action / controller. 401 without a signed-in user, 403 for anyone
    /// else (also Admin / SuperAdmin). The database is asked (DeveloperAccess), not only the token, so a removed developer is
    /// refused without a new login.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
    public sealed class DeveloperOnlyAttribute : Attribute, IAuthorizationFilter
    {
        /// <summary>Tests only: the database to ask (default: CommonUtils.ConnectionString).</summary>
        public static string? ConnectionString { get; set; }

        public void OnAuthorization(AuthorizationFilterContext context)
        {
            string? l_Id = context.HttpContext.User?.FindFirst("id")?.Value;

            if (context.HttpContext.User?.Identity?.IsAuthenticated != true || !int.TryParse(l_Id, out int l_UserId))
            {
                context.Result = new ObjectResult(new ResponseModel { Code = 401, Message = "Sign in first." }) { StatusCode = 401 };
                return;
            }

            if (!DeveloperAccess.IsDeveloper(ConnectionString ?? CommonUtils.ConnectionString, l_UserId))
                context.Result = new ObjectResult(new ResponseModel { Code = 403, Message = "Onboarding is for developers only." }) { StatusCode = 403 };
        }
    }
}
