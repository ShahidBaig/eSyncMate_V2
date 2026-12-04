namespace eSyncMate.Processor.Managers
{
    /// <summary>
    /// Task 00006: an Amazon SP-API call that did not succeed, with Amazon's own answer.
    /// EnsureSuccessStatusCode() only said "Response status code does not indicate success: 400." and dropped the body,
    /// so the route log never showed why Amazon refused (e.g. AMA1000 12/03: createFeedDocument 400 for 22 hours).
    /// </summary>
    public class AmazonApiException : Exception
    {
        private const int MaxBodyLength = 2000;

        public int StatusCode { get; }
        public string ResponseBody { get; }

        public AmazonApiException(string step, int statusCode, string responseBody)
            : base($"Amazon {step} failed: HTTP {statusCode}")
        {
            StatusCode = statusCode;
            ResponseBody = responseBody ?? string.Empty;
        }

        /// <summary>Throws with Amazon's status and answer when the call did not succeed; the request (it may hold credentials) is never included.</summary>
        public static async Task EnsureSuccess(HttpResponseMessage response, string step)
        {
            if (response.IsSuccessStatusCode)
                return;

            string l_Body = string.Empty;

            try
            {
                l_Body = await response.Content.ReadAsStringAsync();
            }
            catch (Exception)
            {
                // no readable body: the status alone is reported
            }

            if (l_Body.Length > MaxBodyLength)
                l_Body = l_Body.Substring(0, MaxBodyLength);

            throw new AmazonApiException(step, (int)response.StatusCode, l_Body);
        }

        /// <summary>Details for the route log: Amazon's answer for an Amazon error, otherwise the fallback.</summary>
        public static string DetailsOf(Exception ex, string fallback = "")
        {
            return ex is AmazonApiException l_Amazon && !string.IsNullOrEmpty(l_Amazon.ResponseBody) ? l_Amazon.ResponseBody : fallback;
        }
    }
}
