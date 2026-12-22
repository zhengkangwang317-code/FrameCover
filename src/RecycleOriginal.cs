using System.IO;
using System.Runtime.InteropServices;
using static FrameCover.VideoFile;

namespace FrameCover;

// The verified output already exists under a distinct name. Never pass it
// or any existing destination to the shell. Keep a second directory entry
// for the original until the shell confirms a real Recycle Bin item.
internal static class RecycleOriginal
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string link, string existing, IntPtr reserved);

    internal static string? Finish(string path, string output, VideoFormat format, Stamp before, string sourceId,
        Stamp after, string outputId, Func<string, bool>? recycle = null)
    {
        string guard = Path.Combine(Path.GetDirectoryName(path)!, ".framecover-" + Guid.NewGuid().ToString("N") +
            ".original" + Path.GetExtension(path));
        bool linked = false, confirmed = false;
        string kept = $"新 MP4 已保存到：\n{output}\n\n未能安全移入回收站，已保留源文件。";
        try
        {
            using (var result = File.OpenRead(output))
            {
                if (Identity(result) != outputId || Stamp.Read(output) != after || Interrupted(output)) return kept;
                using (var f = Locked(path, format, readOnly: true))
                    if (Identity(f) != sourceId || Stamp.Read(path) != before || Interrupted(path)) return kept;
                // Local fixed volumes only. If this filesystem cannot create a
                // safety link, leave both files in place without requesting deletion.
                if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed ||
                    !CreateHardLink(guard, path, IntPtr.Zero)) return kept;
                linked = true;
                using (var safety = File.Open(guard, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    using (var current = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                        if (Identity(safety, true) != sourceId || Identity(current, true) != sourceId ||
                            Stamp.Read(path) != before || Interrupted(path)) throw new IOException();
                    confirmed = recycle != null ? recycle(path) : SendToBin(path, sourceId, before);
                }
                if (!confirmed || File.Exists(path)) throw new IOException();
            }
            if (MatchesName(path, VideoFormat.Mp4))
            {
                using var published = File.Open(output, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (Identity(published) != outputId || Stamp.Read(output) != after ||
                    Interrupted(path) || Interrupted(output)) throw new IOException();
                File.Move(output, path, overwrite: false);
                output = path;
            }
            Refresh(output);
            return null;
        }
        catch (Exception)
        {
            if (!linked) return kept;
            if (confirmed)
                return $"原文件已移到回收站，未能使用原文件名。新 MP4 保留在：\n{output}";
            if (!File.Exists(path))
            {
                try { File.Move(guard, path, overwrite: false); linked = false; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (linked && !SameOriginal(path, guard, sourceId))
                return $"新 MP4 已保存到：\n{output}\n\n请保留原文件的安全副本：\n{guard}";
            return kept;
        }
        finally
        {
            // Only unlink our own extra name when a second original still exists.
            if (linked && (confirmed || SameOriginal(path, guard, sourceId)))
            {
                try
                {
                    using var f = File.Open(guard, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (Identity(f, true) == sourceId) File.Delete(guard);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    static bool SameOriginal(string path, string guard, string id)
    {
        try
        {
            using var f = File.OpenRead(path);
            using var g = File.OpenRead(guard);
            return Identity(f, true) == id && Identity(g, true) == id;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    static bool SendToBin(string path, string id, Stamp before)
    {
        bool done = false;
        var thread = new Thread(() =>
        {
            try
            {
                var cls = Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true)!;
                var op = (IFileOperation)Activator.CreateInstance(cls)!;
                IntPtr item = IntPtr.Zero;
                try
                {
                    Guid iid = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
                    SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item);
                    var progress = new DeleteSink(path, id, before);
                    const uint recycleOnDelete = 0x80000, earlyFailure = 0x100000, silent = 4,
                        noConfirmation = 0x10, noErrorUI = 0x400, wantNukeWarning = 0x4000;
                    op.SetOperationFlags(recycleOnDelete | earlyFailure | silent | noConfirmation | noErrorUI | wantNukeWarning);
                    op.DeleteItem(item, progress);
                    op.PerformOperations();
                    done = progress.Recycled;
                }
                finally
                {
                    if (item != IntPtr.Zero) Marshal.Release(item);
                    Marshal.FinalReleaseComObject(op);
                }
            }
            catch (Exception) { done = false; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return done;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, ref Guid iid, out IntPtr item);

    // Unused IFileOperation slots retain their native order.
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(); void Unadvise(); void SetOperationFlags(uint flags);
        void SetProgressMessage(); void SetProgressDialog(); void SetProperties(); void SetOwnerWindow();
        void ApplyPropertiesToItem(); void ApplyPropertiesToItems(); void RenameItem(); void RenameItems();
        void MoveItem(); void MoveItems(); void CopyItem(); void CopyItems();
        void DeleteItem(IntPtr item, [MarshalAs(UnmanagedType.Interface)] IProgressSink sink);
        void DeleteItems(); void NewItem(); void PerformOperations();
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProgressSink
    {
        void StartOperations(); void FinishOperations(int hr);
        void PreRenameItem(uint flags, nint item, nint name);
        void PostRenameItem(uint flags, nint item, nint name, int hr, nint result);
        void PreMoveItem(uint flags, nint item, nint dest, nint name);
        void PostMoveItem(uint flags, nint item, nint dest, nint name, int hr, nint result);
        void PreCopyItem(uint flags, nint item, nint dest, nint name);
        void PostCopyItem(uint flags, nint item, nint dest, nint name, int hr, nint result);
        [PreserveSig] int PreDeleteItem(uint flags, nint item);
        void PostDeleteItem(uint flags, nint item, int hr, nint result);
        void PreNewItem(uint flags, nint dest, nint name);
        void PostNewItem(uint flags, nint dest, nint name, nint template, uint attrs, int hr, nint result);
        void UpdateProgress(uint total, uint done);
        void ResetTimer(); void PauseTimer(); void ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    sealed class DeleteSink(string path, string id, Stamp before) : IProgressSink
    {
        public bool Recycled { get; private set; }
        public int PreDeleteItem(uint flags, nint item)
        {
            const int cancel = unchecked((int)0x800704C7);
            if ((flags & 0x80) == 0) return cancel; // TSF_DELETE_RECYCLE_IF_POSSIBLE
            try
            {
                using var current = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                return Identity(current, true) == id && Stamp.Read(path) == before && !Interrupted(path) ? 0 : cancel;
            }
            catch (Exception) { return cancel; }
        }
        public void PostDeleteItem(uint flags, nint item, int hr, nint result) => Recycled = hr >= 0 && result != 0;
        public void StartOperations() { }
        public void FinishOperations(int hr) { }
        public void PreRenameItem(uint flags, nint item, nint name) { }
        public void PostRenameItem(uint flags, nint item, nint name, int hr, nint result) { }
        public void PreMoveItem(uint flags, nint item, nint dest, nint name) { }
        public void PostMoveItem(uint flags, nint item, nint dest, nint name, int hr, nint result) { }
        public void PreCopyItem(uint flags, nint item, nint dest, nint name) { }
        public void PostCopyItem(uint flags, nint item, nint dest, nint name, int hr, nint result) { }
        public void PreNewItem(uint flags, nint dest, nint name) { }
        public void PostNewItem(uint flags, nint dest, nint name, nint template, uint attrs, int hr, nint result) { }
        public void UpdateProgress(uint total, uint done) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }
}
