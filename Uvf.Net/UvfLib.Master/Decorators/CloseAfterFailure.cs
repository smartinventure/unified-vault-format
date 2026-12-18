namespace UvfLib.Master.Decorators
{
    /// <summary>
    /// Closes what an open that failed had opened. A close that fails as well must not replace the error of the open,
    /// which tells the caller what is wrong (a damaged file is <c>VAULT_CORRUPTED</c>, not a storage error).
    /// </summary>
    internal static class CloseAfterFailure
    {
        /// <summary>The key in <see cref="Exception.Data"/> of the open's error under which a failed close is kept.</summary>
        public const string DataKey = "UvfLib.CloseAfterFailure";

        /// <summary>Runs the close; if it fails, its exception is attached to <paramref name="error"/>.</summary>
        public static async Task RunAsync(Func<Task> close, Exception error)
        {
            try
            {
                await close().ConfigureAwait(false);
            }
            catch (Exception closeError)
            {
                error.Data[DataKey] = closeError;
            }
        }
    }
}
