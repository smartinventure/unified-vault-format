namespace UvfLib.Master.Decorators
{
    /// <summary>A handle that can hold content which is not in the stored file yet.</summary>
    internal interface IUnsavedContent
    {
        /// <summary>
        /// Writes it to the file, so that another handle finds it there. Called by that handle, which has the turn. If it
        /// fails, the handle still has its content.
        /// </summary>
        void Save(CancellationToken cancellationToken);
    }
}
