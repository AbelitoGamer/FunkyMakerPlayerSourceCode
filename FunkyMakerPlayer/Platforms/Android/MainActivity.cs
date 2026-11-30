#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Views;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.IO;

namespace FunkyMakerPlayer.Platforms.Android
{
    [Activity(
        Label = "@string/app_name",
        MainLauncher = true,
        AlwaysRetainTaskState = true,
        LaunchMode = LaunchMode.SingleInstance,
        ScreenOrientation = ScreenOrientation.UserLandscape,
        ConfigurationChanges = ConfigChanges.Orientation | 
                               ConfigChanges.Keyboard | 
                               ConfigChanges.KeyboardHidden | 
                               ConfigChanges.ScreenSize |
                               ConfigChanges.ScreenLayout |
                               ConfigChanges.SmallestScreenSize |
                               ConfigChanges.UiMode |
                               ConfigChanges.Density |
                               ConfigChanges.FontScale)]
    public class MainActivity : AndroidGameActivity
    {
        private Game1? _game;
        private Action<global::Android.Net.Uri?, string?, Stream?>? _filePickerCallback;
        private Action<List<(global::Android.Net.Uri Uri, string FileName)>?>? _multiFilePickerCallback;
        private Action<global::Android.Net.Uri?>? _folderPickerCallback;
        private Action<global::Android.Net.Uri?>? _genericFolderPickerCallback;
        
        private const int FILE_PICKER_REQUEST_CODE = 1001;
        private const int OPEN_MODS_FOLDER_REQUEST_CODE = 1002;
        private const int FOLDER_PICKER_REQUEST_CODE = 1003;
        private const int MULTI_FILE_PICKER_REQUEST_CODE = 1004;
        private const int GENERIC_FOLDER_PICKER_REQUEST_CODE = 1005;
        
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            
            // Keep screen on during gameplay
            Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
            
            // Request storage permissions for public mods folder
            RequestStoragePermissions();
            
            // Create game instance
            _game = new Game1();
            
            // Set the view FIRST
            SetContentView((View?)_game.Services.GetService(typeof(View)));
            
            // THEN hide system UI after view is set
            HideSystemUI();

            // Back button / gesture goes back one screen in the game instead of leaving it (fork).
            // Android 13+ (and always with targetSdk 36 on Android 16+, predictive back) only
            // delivers it through OnBackInvokedDispatcher; older versions call OnBackPressed.
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                _backCallback = new GameBackCallback();
                OnBackInvokedDispatcher.RegisterOnBackInvokedCallback(
                    global::Android.Window.IOnBackInvokedDispatcher.PriorityDefault, _backCallback);
            }
            
            // Run the game
            _game.Run();
        }
        
        /// <summary>
        /// Hide system UI (status bar and navigation bar) for immersive fullscreen
        /// </summary>
        private void HideSystemUI()
        {
            if (Window?.DecorView == null) return;
            
            // Simple immersive mode that works on all Android versions
            var decorView = Window.DecorView;
            var uiOptions = (int)(
                SystemUiFlags.LayoutStable |
                SystemUiFlags.LayoutHideNavigation |
                SystemUiFlags.LayoutFullscreen |
                SystemUiFlags.HideNavigation |
                SystemUiFlags.Fullscreen |
                SystemUiFlags.ImmersiveSticky
            );
            decorView.SystemUiVisibility = (StatusBarVisibility)uiOptions;
        }
        
        protected override void OnResume()
        {
            base.OnResume();
            // Re-hide system UI when app resumes
            HideSystemUI();
        }
        
        public override void OnWindowFocusChanged(bool hasFocus)
        {
            base.OnWindowFocusChanged(hasFocus);
            // Re-hide system UI when window gains focus
            if (hasFocus)
            {
                HideSystemUI();
            }
        }
        
        /// <summary>
        /// Request storage permissions for accessing public mods folder
        /// </summary>
        private void RequestStoragePermissions()
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.M)
            {
                var permissions = new List<string>();
                
                // For Android 10 and below
                if (Build.VERSION.SdkInt <= BuildVersionCodes.Q)
                {
                    if (CheckSelfPermission(global::Android.Manifest.Permission.ReadExternalStorage) != global::Android.Content.PM.Permission.Granted)
                        permissions.Add(global::Android.Manifest.Permission.ReadExternalStorage);
                    
                    if (CheckSelfPermission(global::Android.Manifest.Permission.WriteExternalStorage) != global::Android.Content.PM.Permission.Granted)
                        permissions.Add(global::Android.Manifest.Permission.WriteExternalStorage);
                }
                // For Android 13+
                else if (OperatingSystem.IsAndroidVersionAtLeast(33))
                {
                    if (CheckSelfPermission(global::Android.Manifest.Permission.ReadMediaAudio) != global::Android.Content.PM.Permission.Granted)
                        permissions.Add(global::Android.Manifest.Permission.ReadMediaAudio);
                }
                
                if (permissions.Count > 0)
                {
                    RequestPermissions(permissions.ToArray(), 1);
                }
            }
        }
        
        /// <summary>
        /// Open Android file picker to select a file
        /// </summary>
        public void PickFile(Action<global::Android.Net.Uri?, string?, Stream?> callback)
        {
            // Complete any superseded pending callback cleanly so awaiting tasks never hang forever
            var prev = _filePickerCallback;
            _filePickerCallback = callback;
            if (prev != null)
                try { prev(null, null, null); } catch { }

            RunOnUiThread(() =>
            {
                try
                {
                    var intent = new Intent(Intent.ActionGetContent);
                    intent.AddCategory(Intent.CategoryOpenable);

                    // Accept .FNMM, .ZIP, .RAR, .PNG, .JSON, .XML, .OSZ, .OSK
                    intent.SetType("*/*");
                    var mimeTypes = new[] { "application/octet-stream", "application/zip", "application/x-zip-compressed", "application/x-rar-compressed", "application/x-rar", "application/vnd.rar", "*/*" };
                    intent.PutExtra(Intent.ExtraMimeTypes, mimeTypes);

                    // Allow browsing all storage locations
                    intent.PutExtra(Intent.ExtraLocalOnly, false);
                    intent.PutExtra(Intent.ExtraAllowMultiple, false);

                    // Try to start from external storage
                    try
                    {
                        var externalStorageUri = global::Android.Net.Uri.Parse("content://com.android.externalstorage.documents/document/primary");
                        intent.PutExtra("android.provider.extra.INITIAL_URI", externalStorageUri);
                    }
                    catch { }

                    StartActivityForResult(Intent.CreateChooser(intent, "Seleccionar archivo"), FILE_PICKER_REQUEST_CODE);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MainActivity] Failed to launch file picker: {ex.Message}");
                    var cb = _filePickerCallback;
                    _filePickerCallback = null;
                    try { cb?.Invoke(null, null, null); } catch { }
                }
            });
        }

        /// <summary>
        /// Opens the Android document picker with multi-select enabled and returns the chosen URIs + display names.
        /// </summary>
        public void PickMultipleFiles(Action<List<(global::Android.Net.Uri Uri, string FileName)>?> callback)
        {
            var prev = _multiFilePickerCallback;
            _multiFilePickerCallback = callback;
            if (prev != null)
                try { prev(null); } catch { }

            RunOnUiThread(() =>
            {
                try
                {
                    var intent = new Intent(Intent.ActionOpenDocument);
                    intent.AddCategory(Intent.CategoryOpenable);
                    intent.SetType("*/*");
                    intent.PutExtra(Intent.ExtraAllowMultiple, true);
                    intent.PutExtra(Intent.ExtraLocalOnly, false);
                    StartActivityForResult(Intent.CreateChooser(intent, "Select note skin files"), MULTI_FILE_PICKER_REQUEST_CODE);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MainActivity] Failed to launch multi-file picker: {ex.Message}");
                    var cb = _multiFilePickerCallback;
                    _multiFilePickerCallback = null;
                    try { cb?.Invoke(null); } catch { }
                }
            });
        }

        /// <summary>
        /// Opens the Android folder picker (SAF tree) and returns the selected tree URI without running mods import.
        /// </summary>
        public void PickDirectory(Action<global::Android.Net.Uri?> callback)
        {
            var prev = _genericFolderPickerCallback;
            _genericFolderPickerCallback = callback;
            if (prev != null)
                try { prev(null); } catch { }

            RunOnUiThread(() =>
            {
                try
                {
                    var intent = new Intent(Intent.ActionOpenDocumentTree);
                    intent.AddFlags(ActivityFlags.GrantReadUriPermission);
                    StartActivityForResult(intent, GENERIC_FOLDER_PICKER_REQUEST_CODE);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MainActivity] Failed to launch directory picker: {ex.Message}");
                    var cb = _genericFolderPickerCallback;
                    _genericFolderPickerCallback = null;
                    try { cb?.Invoke(null); } catch { }
                }
            });
        }

        private string QueryDisplayName(global::Android.Net.Uri uri, string fallbackPrefix = "imported")
        {
            try
            {
                using var cursor = ContentResolver?.Query(uri, null, null, null, null);
                if (cursor != null && cursor.MoveToFirst())
                {
                    var nameIndex = cursor.GetColumnIndex(global::Android.Provider.OpenableColumns.DisplayName);
                    if (nameIndex >= 0)
                    {
                        var name = cursor.GetString(nameIndex);
                        if (!string.IsNullOrWhiteSpace(name))
                            return name;
                    }
                }
            }
            catch { }
            return $"{fallbackPrefix}_{DateTime.Now:yyyyMMdd_HHmmss}";
        }
        
        /// <summary>
        /// Pick a folder using Storage Access Framework (SAF)
        /// This gives persistent read/write access to user-selected folders
        /// </summary>
        public void PickModsFolder(Action<global::Android.Net.Uri?> callback)
        {
            _folderPickerCallback = callback;
            
            // Show instruction dialog BEFORE opening folder picker
            RunOnUiThread(() =>
            {
                var builder = new AlertDialog.Builder(this);
                builder.SetTitle("Grant Folder Access");
                builder.SetMessage(
                    "In the next screen, please select the folder where your mods are stored.\n\n" +
                    "Typical location:\n" +
                    "Documents/FunkyMakerPlayerPublicMods\n\n" +
                    "This will allow the app to read your custom levels, notestyles, and other mods.");
                builder.SetPositiveButton("Continue", (sender, args) =>
                {
                    try
                    {
                        // Use ACTION_OPEN_DOCUMENT_TREE for folder selection
                        var intent = new Intent(Intent.ActionOpenDocumentTree);
                        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission | ActivityFlags.GrantPersistableUriPermission);
                        
                        // Try to start from Documents/FunkyMakerPlayerPublicMods
                        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
                        {
                            try
                            {
                                var initialUri = global::Android.Net.Uri.Parse("content://com.android.externalstorage.documents/document/primary:Documents/FunkyMakerPlayerPublicMods");
                                intent.PutExtra(DocumentsContract.ExtraInitialUri, initialUri);
                            }
                            catch (Exception ex)
                            {
                                Console.WriteLine($"[MainActivity] Could not set initial URI: {ex.Message}");
                            }
                        }
                        
                        StartActivityForResult(intent, FOLDER_PICKER_REQUEST_CODE);
                        Console.WriteLine("[MainActivity] Launched folder picker");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[MainActivity] Error launching folder picker: {ex.Message}");
                        _folderPickerCallback?.Invoke(null);
                        _folderPickerCallback = null;
                    }
                });
                builder.SetNegativeButton("Cancel", (sender, args) =>
                {
                    _folderPickerCallback?.Invoke(null);
                    _folderPickerCallback = null;
                });
                builder.SetOnCancelListener(new DialogCancelListener(() =>
                {
                    _folderPickerCallback?.Invoke(null);
                    _folderPickerCallback = null;
                }));
                
                // Create and show dialog with larger text
                var dialog = builder.Create();
                if (dialog == null) return;
                dialog.Show();
                
                // INCREASE TEXT SIZE for better readability on Android
                var messageView = dialog.FindViewById<global::Android.Widget.TextView>(global::Android.Resource.Id.Message);
                if (messageView != null)
                {
                    messageView.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 20); // 20sp (larger text)
                    messageView.SetLineSpacing(8f, 1.2f); // Better line spacing
                }
                
                var titleView = dialog.FindViewById<global::Android.Widget.TextView>(global::Android.Resource.Id.Title);
                if (titleView != null)
                {
                    titleView.SetTextSize(global::Android.Util.ComplexUnitType.Sp, 24); // 24sp for title
                }
            });
        }
        
        /// <summary>
        /// Open the mods folder directly in file manager (like FNF's "OPEN DATA FOLDER")
        /// Uses a public folder for easy access: /storage/emulated/0/FunkyMakerPlayerPublicMods/mods/
        /// </summary>
        public void OpenModsFolder()
        {
            try
            {
                // Use Documents directory as a safe public location
                var documentsDir = global::Android.OS.Environment.GetExternalStoragePublicDirectory(global::Android.OS.Environment.DirectoryDocuments);
                if (documentsDir == null)
                {
                    Console.WriteLine("[MainActivity] Documents directory is null, using fallback");
                    // Fallback to external files dir (app-private but accessible via file managers)
                    var externalFilesDir = GetExternalFilesDir(null);
                    if (externalFilesDir != null)
                    {
                        documentsDir = new Java.IO.File(externalFilesDir.ParentFile?.ParentFile?.ParentFile, "Documents");
                    }
                }
                
                if (documentsDir == null)
                {
                    ShowModsFolderError("No se pudo acceder al almacenamiento");
                    return;
                }
                
                // Create FunkyMakerPlayerPublicMods/mods/ in Documents
                var funkyMakerPublicDir = new Java.IO.File(documentsDir, "FunkyMakerPlayerPublicMods");
                var modsDir = new Java.IO.File(funkyMakerPublicDir, "mods");
                
                if (!modsDir.Exists())
                {
                    modsDir.Mkdirs();
                }
                
                // Create a README.txt file with instructions
                var readmeFile = new Java.IO.File(modsDir, "README.txt");
                if (!readmeFile.Exists())
                {
                    try
                    {
                        using var writer = new Java.IO.FileWriter(readmeFile);
                        writer.Write(
                            "=== FUNKYMAKER PLAYER - MODS FOLDER ===\n\n" +
                            "Coloca tus archivos .fnmm, .zip o .rar aqui.\n" +
                            "Los niveles apareceran en Freeplay al reiniciar la app.\n\n" +
                            "Formatos soportados:\n" +
                            "- .fnmm (formato nativo)\n" +
                            "- .rar (archivos comprimidos)\n" +
                            "- .zip (archivos comprimidos)\n\n" +
                            "Ruta completa: " + modsDir.AbsolutePath + "\n\n" +
                            "Disfruta! 🎵\n"
                        );
                        writer.Flush();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[MainActivity] Failed to create README: {ex.Message}");
                    }
                }
                
                Console.WriteLine($"[MainActivity] Public mods folder: {modsDir.AbsolutePath}");
                
                // Show success message with folder location
                RunOnUiThread(() =>
                {
                    var toast = global::Android.Widget.Toast.MakeText(
                        this,
                        "📁 Carpeta creada:\nDocuments/FunkyMakerPlayerPublicMods/mods/",
                        global::Android.Widget.ToastLength.Long
                    );
                    toast?.Show();
                });
                
                // Try multiple methods to open the folder in file manager
                
                // Method 1: Try to open with file:// URI (some file managers support this)
                try
                {
                    var fileUri = global::Android.Net.Uri.Parse("file://" + modsDir.AbsolutePath);
                    var intent = new Intent(Intent.ActionView);
                    intent.SetDataAndType(fileUri, "resource/folder");
                    intent.AddFlags(ActivityFlags.NewTask);
                    
                    StartActivity(intent);
                    Console.WriteLine("[MainActivity] Opened with file:// URI");
                    return;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MainActivity] file:// URI method failed: {ex.Message}");
                }
                
                // Method 2: Try with ACTION_GET_CONTENT to let user navigate
                try
                {
                    var intent = new Intent(Intent.ActionGetContent);
                    intent.SetType("*/*");
                    intent.AddCategory(Intent.CategoryOpenable);
                    
                    // Try to set initial directory (may not work on all file managers)
                    var uri = global::Android.Net.Uri.Parse("content://com.android.externalstorage.documents/document/primary:Documents/FunkyMakerPlayerPublicMods/mods");
                    intent.PutExtra("android.provider.extra.INITIAL_URI", uri);
                    
                    StartActivity(Intent.CreateChooser(intent, "Abrir carpeta de mods"));
                    Console.WriteLine("[MainActivity] Opened with ACTION_GET_CONTENT");
                    return;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MainActivity] ACTION_GET_CONTENT method failed: {ex.Message}");
                }
                
                // Method 3: Content URI (original method)
                try
                {
                    var uri = global::Android.Net.Uri.Parse("content://com.android.externalstorage.documents/document/primary:Documents/FunkyMakerPlayerPublicMods/mods");
                    var intent = new Intent(Intent.ActionView);
                    intent.SetDataAndType(uri, "vnd.android.document/directory");
                    intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.GrantReadUriPermission);
                    
                    StartActivity(intent);
                    Console.WriteLine("[MainActivity] Opened with content URI");
                    return;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[MainActivity] Content URI method failed: {ex.Message}");
                }
                
                // Fallback: Show dialog with instructions
                ShowModsFolderInstructions(modsDir);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[MainActivity] Error opening mods folder: {ex.Message}");
                ShowModsFolderError(ex.Message);
            }
        }
        
        /// <summary>
        /// Show error message when mods folder cannot be opened
        /// </summary>
        private void ShowModsFolderError(string error)
        {
            RunOnUiThread(() =>
            {
                var alertBuilder = new AlertDialog.Builder(this);
                alertBuilder.SetTitle("❌ Error");
                alertBuilder.SetMessage($"No se pudo abrir la carpeta de mods:\n\n{error}");
                alertBuilder.SetPositiveButton("OK", (sender, args) => { });
                alertBuilder.Show();
            });
        }
        
        /// <summary>
        /// Show a toast with instructions to navigate to mods folder
        /// </summary>
        private void ShowModsFolderInstructions(Java.IO.File modsDir)
        {
            RunOnUiThread(() =>
            {
                // Show toast notification
                var toast = global::Android.Widget.Toast.MakeText(
                    this,
                    "📁 Carpeta de mods:\nDocuments/FunkyMakerPlayerPublicMods/mods/",
                    global::Android.Widget.ToastLength.Long
                );
                toast?.Show();
                
                // Also show a more detailed dialog
                var alertBuilder = new AlertDialog.Builder(this);
                alertBuilder.SetTitle("📂 Carpeta de Mods Pública");
                alertBuilder.SetMessage(
                    "Tu carpeta de mods está lista! 🎵\n\n" +
                    "📍 Ubicación:\n" +
                    "Documents → FunkyMakerPlayerPublicMods → mods\n\n" +
                    "Pasos para agregar niveles:\n" +
                    "1. Abre tu File Manager (Archivos, Files, etc.)\n" +
                    "2. Ve a la carpeta 'Documents'\n" +
                    "3. Busca 'FunkyMakerPlayerPublicMods'\n" +
                    "4. Entra a la carpeta 'mods'\n" +
                    "5. Copia tus archivos .fnmm, .zip o .rar aquí\n" +
                    "6. Reinicia FunkyMaker Player\n\n" +
                    "💡 TIP: Algunos file managers necesitan actualizar/refrescar para ver la carpeta nueva.\n\n" +
                    "Ruta completa:\n" + modsDir.AbsolutePath
                );
                alertBuilder.SetPositiveButton("Entendido", (sender, args) => { });
                alertBuilder.Show();
            });
        }
        
        protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
        {
            base.OnActivityResult(requestCode, resultCode, data);
            
            if (requestCode == FILE_PICKER_REQUEST_CODE)
            {
                var cb = _filePickerCallback;
                _filePickerCallback = null;

                if (resultCode == Result.Ok && data?.Data != null)
                {
                    Stream? stream = null;
                    bool handedOff = false;
                    try
                    {
                        var uri = data.Data;
                        stream = ContentResolver?.OpenInputStream(uri);
                        string fileName = QueryDisplayName(uri);
                        
                        handedOff = true;
                        cb?.Invoke(uri, fileName, stream);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[MainActivity] Error opening file: {ex.Message}");
                        if (!handedOff)
                            try { stream?.Dispose(); } catch { }
                        cb?.Invoke(null, null, null);
                    }
                }
                else
                {
                    // Cancelled or failed
                    cb?.Invoke(null, null, null);
                }
            }
            else if (requestCode == MULTI_FILE_PICKER_REQUEST_CODE)
            {
                var cb = _multiFilePickerCallback;
                _multiFilePickerCallback = null;

                if (resultCode == Result.Ok && data != null)
                {
                    var picked = new List<(global::Android.Net.Uri Uri, string FileName)>();
                    try
                    {
                        if (data.ClipData != null && data.ClipData.ItemCount > 0)
                        {
                            for (int i = 0; i < data.ClipData.ItemCount; i++)
                            {
                                var uri = data.ClipData.GetItemAt(i)?.Uri;
                                if (uri != null)
                                    picked.Add((uri, QueryDisplayName(uri, $"file_{i}")));
                            }
                        }
                        else if (data.Data != null)
                        {
                            picked.Add((data.Data, QueryDisplayName(data.Data)));
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[MainActivity] Error reading multi-file selection: {ex.Message}");
                    }
                    cb?.Invoke(picked.Count > 0 ? picked : null);
                }
                else
                {
                    cb?.Invoke(null);
                }
            }
            else if (requestCode == GENERIC_FOLDER_PICKER_REQUEST_CODE)
            {
                var cb = _genericFolderPickerCallback;
                _genericFolderPickerCallback = null;
                cb?.Invoke(resultCode == Result.Ok ? data?.Data : null);
            }
            else if (requestCode == FOLDER_PICKER_REQUEST_CODE)
            {
                // User selected a folder with ACTION_OPEN_DOCUMENT_TREE
                var folderCb = _folderPickerCallback;
                _folderPickerCallback = null;

                if (resultCode == Result.Ok && data?.Data != null)
                {
                    var folderUri = data.Data;
                    Console.WriteLine($"[MainActivity] User selected folder: {folderUri}");
                    
                    try
                    {
                        // Take persistent permission for this folder
                        var takeFlags = ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission;
                        ContentResolver?.TakePersistableUriPermission(folderUri, takeFlags);
                        Console.WriteLine($"[MainActivity] Granted persistent permissions for: {folderUri}");
                        
                        // Save the URI to preferences
                        var prefs = GetSharedPreferences("FunkyMakerPlayer", FileCreationMode.Private);
                        var editor = prefs?.Edit();
                        editor?.PutString("mods_folder_uri", folderUri.ToString());
                        editor?.Apply();
                        Console.WriteLine($"[MainActivity] Saved mods folder URI to preferences");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[MainActivity] Error taking persistent permission: {ex.Message}");
                    }

                    // Copy on a background thread (no ANR); TryBegin first, on this thread, so the
                    // FOLDER ACCESS screen shows the progress from the very next frame (ModsImport.cs).
                    if (!ModsImport.TryBegin())
                    {
                        Console.WriteLine("[MainActivity] An import is already running; ignored");
                        folderCb?.Invoke(null);
                    }
                    else
                    {
                        System.Threading.Tasks.Task.Run(() =>
                        {
                            Console.WriteLine($"[MainActivity] Starting background import from selected folder...");
                            ModsImport.Run(folderUri);
                            folderCb?.Invoke(folderUri);
                        });
                    }
                }
                else
                {
                    // Cancelled
                    Console.WriteLine($"[MainActivity] Folder picker cancelled");
                    folderCb?.Invoke(null);
                }
            }
            else if (requestCode == OPEN_MODS_FOLDER_REQUEST_CODE)
            {
                // User selected a folder with ACTION_OPEN_DOCUMENT_TREE
                // We can optionally handle persistent permissions here
                if (resultCode == Result.Ok && data?.Data != null)
                {
                    Console.WriteLine($"[MainActivity] User selected folder: {data.Data}");
                }
            }
        }
        
        private GameBackCallback? _backCallback;

        private sealed class GameBackCallback : Java.Lang.Object, global::Android.Window.IOnBackInvokedCallback
        {
            public void OnBackInvoked() => Game1.RequestAndroidBack();
        }

        private sealed class DialogCancelListener : Java.Lang.Object, IDialogInterfaceOnCancelListener
        {
            private readonly Action _onCancel;
            public DialogCancelListener(Action onCancel) => _onCancel = onCancel;
            public void OnCancel(IDialogInterface? dialog) => _onCancel();
        }

#pragma warning disable CS0672, CA1422 // OnBackPressed is obsolete, but it is what Android < 13 calls
        public override void OnBackPressed() => Game1.RequestAndroidBack();
#pragma warning restore CS0672, CA1422

        protected override void OnDestroy()
        {
            if (_backCallback != null && OperatingSystem.IsAndroidVersionAtLeast(33))
                OnBackInvokedDispatcher.UnregisterOnBackInvokedCallback(_backCallback);
            _game?.Dispose();
            base.OnDestroy();
        }
    }
}
#endif