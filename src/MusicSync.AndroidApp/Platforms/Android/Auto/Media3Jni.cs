using Android.Runtime;
using AndroidX.Concurrent.Futures;
using AndroidX.Media3.Common;
using AndroidX.Media3.Session;
using Google.Common.Util.Concurrent;
using static AndroidX.Media3.Session.MediaLibraryService;

namespace MusicSync.AndroidApp.Auto;

/// <summary>
/// Wywołania Media3 z listą elementów, robione bezpośrednio przez JNI z <c>java.util.ArrayList</c>.
/// Przeciążenia z <c>IList&lt;MediaItem&gt;</c> w bindingu Media3 1.11.1 przekazują do Javy pustą listę
/// (to samo co przy <c>setMediaItems</c> w odtwarzaczu, MS-42) — auto pokazywałoby puste katalogi.
/// </summary>
internal static class Media3Jni
{
    private const string LibraryResultClass = "androidx/media3/session/LibraryResult";
    private const string ItemsWithStartPositionClass = "androidx/media3/session/MediaSession$MediaItemsWithStartPosition";

    /// <summary><c>LibraryResult.ofItemList(List, LibraryParams)</c>.</summary>
    public static LibraryResult OfItemList(IReadOnlyList<MediaItem> items, LibraryParams? parameters)
    {
        using var list = ToArrayList(items);
        var type = JNIEnv.FindClass(LibraryResultClass);
        try
        {
            var method = JNIEnv.GetStaticMethodID(
                type,
                "ofItemList",
                "(Ljava/util/List;Landroidx/media3/session/MediaLibraryService$LibraryParams;)Landroidx/media3/session/LibraryResult;");
            var handle = JNIEnv.CallStaticObjectMethod(
                type,
                method,
                new JValue(list),
                new JValue(parameters?.Handle ?? IntPtr.Zero));
            return Java.Lang.Object.GetObject<LibraryResult>(handle, JniHandleOwnership.TransferLocalRef)!;
        }
        finally
        {
            JNIEnv.DeleteGlobalRef(type);
        }
    }

    /// <summary><c>new MediaSession.MediaItemsWithStartPosition(List, int, long)</c>.</summary>
    public static MediaSession.MediaItemsWithStartPosition ItemsWithStartPosition(
        IReadOnlyList<MediaItem> items,
        int startIndex,
        long startPositionMs)
    {
        using var list = ToArrayList(items);
        var type = JNIEnv.FindClass(ItemsWithStartPositionClass);
        try
        {
            var constructor = JNIEnv.GetMethodID(type, "<init>", "(Ljava/util/List;IJ)V");
            var handle = JNIEnv.NewObject(
                type,
                constructor,
                new JValue(list),
                new JValue(startIndex),
                new JValue(startPositionMs));
            return Java.Lang.Object.GetObject<MediaSession.MediaItemsWithStartPosition>(handle, JniHandleOwnership.TransferLocalRef)!;
        }
        finally
        {
            JNIEnv.DeleteGlobalRef(type);
        }
    }

    /// <summary>Przyszłość Javy rozwiązywana wynikiem zadania .NET (błąd → wyjątek w przyszłości).</summary>
    public static IListenableFuture ToFuture<T>(Func<Task<T>> work)
        where T : Java.Lang.Object
    {
        return CallbackToFutureAdapter.GetFuture(new Resolver<T>(work))!;
    }

    /// <summary>Pole <c>MediaItem.requestMetadata</c> (binding go nie wystawia — nazwa zderza się z typem zagnieżdżonym).</summary>
    public static MediaItem.RequestMetadata? RequestMetadataOf(MediaItem item)
    {
        var type = JNIEnv.GetObjectClass(item.Handle);
        try
        {
            var field = JNIEnv.GetFieldID(type, "requestMetadata", "Landroidx/media3/common/MediaItem$RequestMetadata;");
            var handle = JNIEnv.GetObjectField(item.Handle, field);
            return Java.Lang.Object.GetObject<MediaItem.RequestMetadata>(handle, JniHandleOwnership.TransferLocalRef);
        }
        finally
        {
            JNIEnv.DeleteLocalRef(type);
        }
    }

    private sealed class Resolver<T>(Func<Task<T>> work) : Java.Lang.Object, CallbackToFutureAdapter.IResolver
        where T : Java.Lang.Object
    {
        public Java.Lang.Object AttachCompleter(CallbackToFutureAdapter.Completer? completer)
        {
            _ = CompleteAsync(completer!);
            return new Java.Lang.String("MusicSync Android Auto");
        }

        private async Task CompleteAsync(CallbackToFutureAdapter.Completer completer)
        {
            try
            {
                completer.Set(await work().ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                Android.Util.Log.Warn(AutoLibraryCallback.LogTag, $"Android Auto: {ex}");
                completer.SetException(new Java.Lang.IllegalStateException(ex.Message));
            }
        }
    }

    private static Java.Util.ArrayList ToArrayList(IReadOnlyList<MediaItem> items)
    {
        var list = new Java.Util.ArrayList(items.Count);
        foreach (var item in items)
        {
            list.Add(item);
        }

        return list;
    }
}
