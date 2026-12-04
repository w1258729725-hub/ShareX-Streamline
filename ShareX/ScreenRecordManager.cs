#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using ShareX.HelpersLib;
using ShareX.Localization;
using ShareX.ScreenCaptureLib;
using ShareX.ScreenCaptureLib.Presentation.RegionCapture;
using ShareX.Tools;
using Avalonia.Threading;
using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using MessageBox = ShareX.AvaloniaUI.MessageBox;
using MessageBoxButtons = ShareX.AvaloniaUI.MessageBoxButtons;
using MessageBoxIcon = ShareX.AvaloniaUI.MessageBoxIcon;
using NativeRecordingOptions = ShareX.ScreenRecordingLib.RecordingOptions;
using NativeRecordingResult = ShareX.ScreenRecordingLib.RecordingResult;
using NativeScreenRecorder = ShareX.ScreenRecordingLib.ScreenRecorder;

namespace ShareX
{
    public static class ScreenRecordManager
    {
        public static bool IsRecording { get; private set; }

        private static ScreenRecorder screenRecorder;
        private static NativeScreenRecorder nativeRecorder;
        private static ScreenRecordWindow recordForm;
        private static ScreenRecorderBarWindow configurationBar;

        public static async void StartStopRecording(ScreenRecordOutput outputType, ScreenRecordStartMethod startMethod, TaskSettings taskSettings)
        {
            if (IsRecording)
            {
                if (configurationBar != null)
                {
                    configurationBar.RequestRecord();
                }
                else if (recordForm != null && !recordForm.IsDisposed)
                {
                    recordForm.StartStopRecording();
                }
            }
            else
            {
                await StartRecording(outputType, taskSettings, startMethod);
            }
        }

        public static void StopRecording()
        {
            configurationBar?.Cancel();
            if (recordForm?.Status == ScreenRecordingStatus.Aborted || recordForm?.RestartRequested == true)
                nativeRecorder?.RequestAbort();
            else nativeRecorder?.RequestStop();
            if (IsRecording && screenRecorder != null)
            {
                screenRecorder.StopRecording();
            }
        }

        public static void PauseScreenRecording()
        {
            if (IsRecording && recordForm != null && !recordForm.IsDisposed)
            {
                recordForm.PauseResumeRecording();
            }
        }

        public static void AbortRecording()
        {
            configurationBar?.Cancel();
            if (IsRecording && recordForm != null && !recordForm.IsDisposed)
            {
                recordForm.AbortRecording();
            }
        }

        private static async Task StartRecording(ScreenRecordOutput outputType, TaskSettings taskSettings, ScreenRecordStartMethod startMethod = ScreenRecordStartMethod.Region)
        {
            bool useNative = taskSettings.CaptureSettings.ScreenRecordUseNative;
            bool isGif = outputType == ScreenRecordOutput.GIF;
            if (!useNative && isGif)
            {
                taskSettings.CaptureSettings.FFmpegOptions.VideoCodec = FFmpegVideoCodec.gif;
            }

            if (!useNative && taskSettings.CaptureSettings.FFmpegOptions.IsAnimatedImage)
            {
                taskSettings.CaptureSettings.ScreenRecordTwoPassEncoding = true;
            }

            bool useGifFps = isGif || (!useNative && taskSettings.CaptureSettings.FFmpegOptions.VideoCodec == FFmpegVideoCodec.gif);
            int fps = useGifFps ? taskSettings.CaptureSettings.GIFFPS : taskSettings.CaptureSettings.ScreenRecordFPS;

            if (useNative)
                DebugHelper.WriteLine("Starting native screen recording. {0}, FPS: {1}", isGif ? "Adaptive GIF" : "H.264/AAC MP4", fps);
            else
                DebugHelper.WriteLine("Starting screen recording. Video encoder: \"{0}\", Audio encoder: \"{1}\", FPS: {2}",
                    taskSettings.CaptureSettings.FFmpegOptions.VideoCodec.GetDescription(), taskSettings.CaptureSettings.FFmpegOptions.AudioCodec.GetDescription(), fps);

            if (!useNative && !TaskHelpers.CheckFFmpeg(taskSettings))
            {
                return;
            }

            if (!useNative && !taskSettings.CaptureSettings.FFmpegOptions.IsSourceSelected)
            {
                MessageBox.Show(Strings.FFmpeg_FFmpeg_video_and_audio_source_both_can_t_be__None__,
                    "ShareX - " + Strings.FFmpeg_FFmpeg_error, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (taskSettings.GeneralSettings.ToastWindowAutoHide)
            {
                await NotificationWindow.CloseActiveWindowAsync();
            }

            Rectangle captureRectangle = Rectangle.Empty;
            IntPtr captureWindow = IntPtr.Zero;
            TaskMetadata metadata = new TaskMetadata();
            bool evenSize = useNative ? !isGif : taskSettings.CaptureSettings.FFmpegOptions.IsEvenSizeRequired;
            bool regionFlow = startMethod == ScreenRecordStartMethod.Region;

            if (regionFlow)
            {
                // The setup bar is shown underneath the region overlay: the selection stays editable there and
                // pressing Record in the bar commits it and starts recording right away.
                if (IsRecording || screenRecorder != null || nativeRecorder != null)
                {
                    return;
                }

                IsRecording = true;

                RegionPickResult picked = await PickRegionWithSetupBarAsync(taskSettings, useGifFps, useNative, evenSize);

                if (picked == null)
                {
                    IsRecording = false;
                    return;
                }

                captureRectangle = picked.Rectangle;
                metadata.UpdateInfo(picked.WindowInfo);
                fps = useGifFps ? taskSettings.CaptureSettings.GIFFPS : taskSettings.CaptureSettings.ScreenRecordFPS;
            }
            else
            {
                switch (startMethod)
                {
                    case ScreenRecordStartMethod.ActiveWindow:
                        if (taskSettings.CaptureSettings.CaptureClientArea)
                        {
                            captureRectangle = CaptureHelpers.GetActiveWindowClientRectangle();
                        }
                        else
                        {
                            captureRectangle = CaptureHelpers.GetActiveWindowRectangle();
                        }

                        IntPtr handle = NativeMethods.GetForegroundWindow();
                        if (!taskSettings.CaptureSettings.CaptureClientArea) captureWindow = handle;
                        WindowInfo activeWindowInfo = new WindowInfo(handle);
                        metadata.UpdateInfo(activeWindowInfo);
                        break;
                    case ScreenRecordStartMethod.CustomRegion:
                        captureRectangle = taskSettings.CaptureSettings.CaptureCustomRegion;
                        break;
                    case ScreenRecordStartMethod.LastRegion:
                        captureRectangle = ApplicationState.Settings.ScreenRecordRegion;
                        break;
                }
            }

            Rectangle screenRectangle = CaptureHelpers.GetScreenBounds();
            captureRectangle = Rectangle.Intersect(captureRectangle, screenRectangle);

            if (evenSize)
            {
                captureRectangle = CaptureHelpers.EvenRectangleSize(captureRectangle);
            }

            if (!regionFlow)
            {
                if (IsRecording || !captureRectangle.IsValid() || screenRecorder != null || nativeRecorder != null)
                {
                    return;
                }

                IsRecording = true;
            }
            else if (!captureRectangle.IsValid())
            {
                IsRecording = false;
                return;
            }

            bool showSetupBar = taskSettings.CaptureSettings.ScreenRecordShowBar && !regionFlow;

            if (showSetupBar)
            {
                try
                {
                    configurationBar = new ScreenRecorderBarWindow(taskSettings, captureRectangle, captureWindow, useGifFps, useNative, evenSize);
                    bool record = await configurationBar.ShowSetupAsync();
                    configurationBar.Commit(taskSettings);
                    SettingManager.SaveApplicationConfigAsync();
                    SettingManager.SaveHotkeysConfigAsync();
                    if (!record)
                    {
                        IsRecording = false;
                        return;
                    }
                    captureRectangle = configurationBar.RecordingRegion;
                    captureWindow = configurationBar.CaptureWindow;
                    fps = useGifFps ? taskSettings.CaptureSettings.GIFFPS : taskSettings.CaptureSettings.ScreenRecordFPS;
                }
                catch (Exception ex)
                {
                    IsRecording = false;
                    DebugHelper.WriteException(ex);
                    MessageBox.Show(ex.Message, "ShareX", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                finally
                {
                    configurationBar?.Cancel();
                    configurationBar = null;
                }
            }

            ApplicationState.Settings.ScreenRecordRegion = captureRectangle;

            string path = "";
            string concatPath = "";
            string tempPath = "";
            bool abortRequested = false;

            float duration = taskSettings.CaptureSettings.ScreenRecordFixedDuration ? taskSettings.CaptureSettings.ScreenRecordDuration : 0;

            recordForm = new ScreenRecordWindow(captureRectangle)
            {
                ActivateWindow = startMethod == ScreenRecordStartMethod.Region,
                Duration = duration,
                AskConfirmationOnAbort = taskSettings.CaptureSettings.ScreenRecordAskConfirmationOnAbort,
                ShowRecordingTimer = taskSettings.CaptureSettings.ScreenRecordShowTimer,
                ShowRecordingButtonLabels = taskSettings.CaptureSettings.ScreenRecordShowButtonLabels
            };
            recordForm.UseInProcessPause = useNative;
            recordForm.ExcludeFromCapture = useNative;
            recordForm.PauseRequested += () => nativeRecorder?.Pause();
            recordForm.ResumeRequested += () =>
            {
                if (captureWindow == IntPtr.Zero) nativeRecorder?.Resume(recordForm.RecordingRegion);
                else nativeRecorder?.Resume();
            };

            recordForm.StopRequested += StopRecording;
            recordForm.Show();

            // A recording that goes straight to the trimmer is written to a temporary folder, so nothing is saved
            // until the user explicitly exports it. The trimmer removes the temporary file when it closes.
            bool temporaryRecording = !isGif && taskSettings.CaptureSettings.ScreenRecordOpenVideoTrimmerAfterRecording;

            _ = Task.Run(async () =>
            {
                try
                {
                    string extension;
                    if (useNative && isGif)
                    {
                        extension = "gif";
                    }
                    else if (useNative || taskSettings.CaptureSettings.ScreenRecordTwoPassEncoding)
                    {
                        extension = "mp4";
                    }
                    else
                    {
                        extension = taskSettings.CaptureSettings.FFmpegOptions.Extension;
                    }
                    string targetFolder = temporaryRecording
                        ? GetTemporaryRecordingsFolder()
                        : TaskHelpers.GetScreenshotsFolder(taskSettings, metadata);
                    string fileName = TaskHelpers.GetFileName(taskSettings, extension, metadata);
                    string requestedPath = Path.Combine(targetFolder, fileName);
                    bool nativeOverwriteCandidate = useNative && File.Exists(requestedPath);
                    path = temporaryRecording
                        ? FileHelpers.GetUniqueFilePath(requestedPath)
                        : TaskHelpers.HandleExistsFile(requestedPath, taskSettings);
                    bool replaceNativeOutput = nativeOverwriteCandidate && string.Equals(path, requestedPath, StringComparison.OrdinalIgnoreCase);

                    if (string.IsNullOrEmpty(path))
                    {
                        abortRequested = true;
                    }
                    else if (!useNative)
                    {
                        concatPath = FileHelpers.AppendTextToFileName(path, "-concat");
                        FileHelpers.DeleteFile(concatPath);
                        tempPath = FileHelpers.AppendTextToFileName(path, "-temp");
                        FileHelpers.DeleteFile(tempPath);
                    }

                    if (useNative && !abortRequested)
                    {
                        abortRequested = await RecordNativeAsync(path, captureWindow, taskSettings, replaceNativeOutput, isGif);
                    }

                    while (!useNative && !abortRequested && (recordForm.Status == ScreenRecordingStatus.Waiting || recordForm.Status == ScreenRecordingStatus.Paused))
                    {
                        recordForm.ChangeState(ScreenRecordState.BeforeStart);

                        if (recordForm.Status == ScreenRecordingStatus.Paused)
                        {
                            recordForm.RecordResetEvent.WaitOne();
                        }
                        else
                        {
                            int delay = taskSettings.CaptureSettings.ScreenRecordStartDelayEnabled
                                ? (int)(taskSettings.CaptureSettings.ScreenRecordStartDelay * 1000) : 0;

                            if (delay > 0)
                            {
                                recordForm.InvokeSafe(() => recordForm.StartCountdown(delay));

                                recordForm.RecordResetEvent.WaitOne(delay);
                            }
                        }

                        if (recordForm.Status == ScreenRecordingStatus.Aborted)
                        {
                            abortRequested = true;
                        }

                        if (recordForm.ConsumeRestartRequest())
                        {
                            screenRecorder?.Dispose();
                            screenRecorder = null;
                            FileHelpers.DeleteFile(path);
                            FileHelpers.DeleteFile(concatPath);
                            FileHelpers.DeleteFile(tempPath);
                        }

                        if (recordForm.Status == ScreenRecordingStatus.Waiting || recordForm.Status == ScreenRecordingStatus.Paused)
                        {
                            if (recordForm.Status == ScreenRecordingStatus.Paused && File.Exists(path))
                            {
                                FileHelpers.RenameFile(path, concatPath);
                            }

                            recordForm.ChangeState(ScreenRecordState.AfterStart);

                            captureRectangle = recordForm.RecordingRegion;

                            ScreenRecordingOptions options = new ScreenRecordingOptions()
                            {
                                IsRecording = true,
                                IsLossless = taskSettings.CaptureSettings.ScreenRecordTwoPassEncoding,
                                FFmpeg = taskSettings.CaptureSettings.FFmpegOptions,
                                FPS = fps,
                                Duration = duration,
                                OutputPath = path,
                                CaptureArea = captureRectangle,
                                DrawCursor = taskSettings.CaptureSettings.ScreenRecordShowCursor
                            };

                            Screenshot screenshot = TaskHelpers.GetScreenshot(taskSettings);
                            screenshot.CaptureCursor = taskSettings.CaptureSettings.ScreenRecordShowCursor;

                            screenRecorder?.Dispose();
                            screenRecorder = new ScreenRecorder(ScreenRecordOutput.FFmpeg, options, screenshot, captureRectangle);
                            screenRecorder.RecordingStarted += ScreenRecorder_RecordingStarted;
                            screenRecorder.EncodingProgressChanged += ScreenRecorder_EncodingProgressChanged;
                            using (IDisposable highlighter = taskSettings.CaptureSettings.ScreenRecordMouseHighlighter
                                ? await MouseHighlighterManager.BeginRecordingAsync(taskSettings.ToolsSettingsReference.MouseHighlighterOptions)
                                : null)
                            using (IDisposable inputHints = taskSettings.CaptureSettings.ScreenRecordShowInputOverlay && captureWindow == IntPtr.Zero
                                ? await RecordingInputOverlayManager.TryBeginRecordingAsync(captureRectangle,
                                    taskSettings.CaptureSettings.ScreenRecordInputOverlayOptions) : null)
                            {
                                if (recordForm.Status != ScreenRecordingStatus.Aborted && recordForm.Status != ScreenRecordingStatus.Stopped)
                                {
                                    screenRecorder.StartRecording();
                                }
                            }
                            recordForm.ChangeState(ScreenRecordState.RecordingEnd);

                            if (recordForm.Status == ScreenRecordingStatus.Aborted)
                            {
                                abortRequested = true;
                            }

                            if (recordForm.RestartRequested)
                            {
                                continue;
                            }
                        }

                        TaskHelpers.PlayNotificationSoundAsync(NotificationSound.ActionCompleted, taskSettings);

                        if (File.Exists(concatPath))
                        {
                            using (FFmpegCLIManager ffmpeg = new FFmpegCLIManager(taskSettings.CaptureSettings.FFmpegOptions.FFmpegPath))
                            {
                                ffmpeg.ShowError = true;
                                ffmpeg.ConcatenateVideos(new string[] { concatPath, path }, tempPath, true);
                                FileHelpers.RenameFile(tempPath, path);
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    DebugHelper.WriteException(e);
                    if (useNative)
                    {
                        abortRequested = true;
                        recordForm.InvokeSafe(() => MessageBox.Show(e.Message, "ShareX", MessageBoxButtons.OK, MessageBoxIcon.Error));
                    }
                }

                if (!useNative && taskSettings.CaptureSettings.ScreenRecordTwoPassEncoding && !abortRequested && screenRecorder != null && File.Exists(path))
                {
                    recordForm.ChangeState(ScreenRecordState.Encoding);

                    path = ProcessTwoPassEncoding(path, metadata, taskSettings);
                }

                if (recordForm != null)
                {
                    recordForm.InvokeSafe(() =>
                    {
                        recordForm.Close();
                        recordForm.Dispose();
                        recordForm = null;
                    });
                }

                if (screenRecorder != null)
                {
                    screenRecorder.Dispose();
                    screenRecorder = null;
                }
                if (nativeRecorder != null)
                {
                    await nativeRecorder.DisposeAsync();
                    nativeRecorder = null;
                }

                if (abortRequested && !useNative)
                {
                    FileHelpers.DeleteFile(path);
                }

                FileHelpers.DeleteFile(concatPath);
                FileHelpers.DeleteFile(tempPath);
            }).ContinueWith(task =>
                {
                    // ContinueInCurrentContext does not observe faults, so log them here. Without this a failure
                    // inside the recording task resets the UI silently and leaves no trace in the log.
                    if (task.Exception != null)
                    {
                        DebugHelper.WriteException(task.Exception.GetBaseException(), "Screen recording task failed.");
                    }
                }, TaskScheduler.Default)
                .ContinueInCurrentContext(() =>
            {
                if (temporaryRecording)
                {
                    // Nothing is saved, uploaded or renamed automatically: the trimmer owns the temporary file and
                    // deletes it on close unless the user exports it.
                    abortRequested = false;
                    IsRecording = false;

                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    {
                        OpenVideoTrimmerAfterRecording(path, taskSettings, isGif);
                    }

                    return;
                }

                void FinishRecording(AfterCaptureWindowResult result)
                {
                    if (result.Accepted)
                    {
                        string customFileName = result.FileName;

                        if (!string.IsNullOrEmpty(customFileName))
                        {
                            string currentFileName = Path.GetFileNameWithoutExtension(path);
                            string ext = Path.GetExtension(path);

                            if (!currentFileName.Equals(customFileName, StringComparison.OrdinalIgnoreCase))
                            {
                                path = FileHelpers.RenameFile(path, customFileName + ext);
                            }
                        }

                        WorkerTask task = WorkerTask.CreateFileJobTask(path, metadata, taskSettings, customFileName);
                        TaskManager.Start(task);

                        OpenVideoTrimmerAfterRecording(path, taskSettings, isGif);
                    }

                    abortRequested = false;
                    IsRecording = false;
                }

                if (!abortRequested && !string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    TaskHelpers.ShowAfterCaptureWindow(taskSettings, FinishRecording, null, path);
                }
                else
                {
                    abortRequested = false;
                    IsRecording = false;
                }
            });
        }

        private static bool IsVideoFile(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp4" or ".mkv" or ".webm" or ".mov" or ".avi" or ".m4v" or ".wmv" or ".ts" or ".mts" or ".m2ts" => true,
            _ => false
        };

        private sealed record RegionPickResult(Rectangle Rectangle, WindowInfo WindowInfo);

        /// <summary>
        /// Shows the recorder setup bar next to the region overlay and waits for its Record button. The overlay
        /// stays open after a selection, so pressing Record commits that selection and recording starts on it
        /// without a second confirmation step. Cancelling either window ends the flow.
        /// </summary>
        private static async Task<RegionPickResult> PickRegionWithSetupBarAsync(TaskSettings taskSettings, bool useGifFps,
            bool useNative, bool evenSize)
        {
            Rectangle captureRectangle = Rectangle.Empty;

            ScreenRecorderBarWindow bar = new(taskSettings, Rectangle.Empty, IntPtr.Zero, useGifFps, useNative,
                evenSize, showRegionOutline: false);

            bar.ExternalRecordRequest = () =>
            {
                RegionCaptureWindow overlay = RegionCaptureIntegration.ActiveWindow;

                if (overlay == null || !overlay.TryGetSelectionScreenRectangle(out Rectangle selected))
                {
                    return false;
                }

                captureRectangle = selected;
                overlay.CompleteSelectionFromHost();
                return true;
            };

            configurationBar = bar;

            // The bar stays hidden until the user selects or starts drawing a region, then follows it live.
            Task<bool> barTask = bar.ShowSetupAsync(startHidden: true);
            Task<(Rectangle Rectangle, WindowInfo WindowInfo)?> pickTask = RegionCaptureTasks.GetRectangleRegionAsync(
                taskSettings.CaptureSettings.RegionCaptureOptions, hostControlledCompletion: true);

            // Cancelling the overlay (Esc) has to close the bar too, otherwise nothing would finish the flow.
            _ = pickTask.ContinueWith(task =>
            {
                if (task.Result == null)
                {
                    Dispatcher.UIThread.Post(bar.Cancel);
                }
            }, TaskScheduler.Default);

            RegionCaptureWindow subscribed = null;

            void SyncBarWithSelection()
            {
                RegionCaptureWindow overlay = RegionCaptureIntegration.ActiveWindow;

                if (overlay == null || bar.IsClosed)
                {
                    return;
                }

                bool hasSelection = overlay.TryGetSelectionScreenRectangle(out Rectangle live);

                if (hasSelection)
                {
                    bar.UpdateRecordingRegion(live);
                }

                // Hidden while nothing is selected or being drawn; shown as soon as the selection starts.
                bar.SetBarVisible(hasSelection || overlay.IsSelecting);
            }

            // A double click inside the selection is the same as pressing Record in the bar.
            void OnCommitRequested()
            {
                if (bar.IsClosed)
                {
                    return;
                }

                bar.RequestRecord();
            }

            // The overlay covers the whole screen, so keep the bar on top of it. The selection itself is pushed
            // by the overlay's SelectionChanged event, so the bar follows the region without any polling lag.
            DispatcherTimer keepOnTop = new() { Interval = TimeSpan.FromMilliseconds(150) };
            keepOnTop.Tick += (_, _) =>
            {
                if (bar.IsClosed)
                {
                    return;
                }

                bar.BringToFront();

                RegionCaptureWindow overlay = RegionCaptureIntegration.ActiveWindow;

                if (overlay != null && !ReferenceEquals(overlay, subscribed))
                {
                    if (subscribed != null)
                    {
                        subscribed.SelectionChanged -= SyncBarWithSelection;
                        subscribed.CommitRequested -= OnCommitRequested;
                    }

                    subscribed = overlay;
                    subscribed.SelectionChanged += SyncBarWithSelection;
                    subscribed.CommitRequested += OnCommitRequested;
                    SyncBarWithSelection();
                }
            };
            keepOnTop.Start();

            bool record;

            try
            {
                record = await barTask;
            }
            finally
            {
                keepOnTop.Stop();

                if (subscribed != null)
                {
                    subscribed.SelectionChanged -= SyncBarWithSelection;
                    subscribed.CommitRequested -= OnCommitRequested;
                }
            }

            if (!record)
            {
                RegionCaptureIntegration.ActiveWindow?.CancelFromHost();
                await pickTask;
                if (ReferenceEquals(configurationBar, bar)) configurationBar = null;
                bar.Cancel();
                return null;
            }

            (Rectangle Rectangle, WindowInfo WindowInfo)? selection = await pickTask;

            if (ReferenceEquals(configurationBar, bar))
            {
                configurationBar = null;
            }

            if (selection == null)
            {
                bar.Cancel();
                return null;
            }

            bar.Commit(taskSettings);
            SettingManager.SaveApplicationConfigAsync();
            SettingManager.SaveHotkeysConfigAsync();

            return new RegionPickResult(selection.Value.Rectangle, selection.Value.WindowInfo);
        }

        /// <summary>
        /// Opens the trimmer for a finished video recording so the clip can be trimmed and then copied to the
        /// clipboard or saved locally. GIF and animated image recordings are left untouched.
        /// </summary>
        private static void OpenVideoTrimmerAfterRecording(string path, TaskSettings taskSettings, bool isGif)
        {
            if (isGif || !taskSettings.CaptureSettings.ScreenRecordOpenVideoTrimmerAfterRecording)
            {
                return;
            }

            if (string.IsNullOrEmpty(path) || !File.Exists(path) || !IsVideoFile(path))
            {
                return;
            }

            TaskHelpers.OpenVideoTrimmer(taskSettings, path, deleteSourceOnClose: true);
        }

        /// <summary>Folder for recordings that are only kept until the trimmer closes.</summary>
        private static string GetTemporaryRecordingsFolder()
        {
            string folder = Path.Combine(Path.GetTempPath(), "ShareX", "Recordings");
            Directory.CreateDirectory(folder);
            return folder;
        }

        private static async Task<bool> RecordNativeAsync(string path, IntPtr captureWindow, TaskSettings settings, bool replaceExisting, bool isGif)
        {
            // HandleExistsFile has already applied the user's overwrite policy. Commit a completed
            // recording afterward so aborts, restarts and startup errors preserve an existing file.
            string recordingPath = Path.Combine(Path.GetDirectoryName(path), $"{Path.GetFileNameWithoutExtension(path)}-recording-{Guid.NewGuid():N}{Path.GetExtension(path)}");
            while (true)
            {
                bool completed = false;
                NativeRecordingOptions options = new()
                {
                    OutputPath = recordingPath,
                    Region = recordForm.RecordingRegion,
                    WindowHandle = captureWindow,
                    FramesPerSecond = isGif ? settings.CaptureSettings.GIFFPS : settings.CaptureSettings.ScreenRecordFPS,
                    VideoBitrate = settings.CaptureSettings.ScreenRecordVideoBitrate * 1000,
                    CaptureSystemAudio = !isGif && settings.CaptureSettings.ScreenRecordSystemAudio,
                    SystemAudioDeviceId = settings.CaptureSettings.ScreenRecordSystemAudioDeviceId,
                    SystemAudioGain = settings.CaptureSettings.ScreenRecordSystemAudioGain,
                    CaptureMicrophone = !isGif && settings.CaptureSettings.ScreenRecordMicrophone,
                    MicrophoneDeviceId = settings.CaptureSettings.ScreenRecordMicrophoneDeviceId,
                    MicrophoneGain = settings.CaptureSettings.ScreenRecordMicrophoneGain,
                    CaptureCamera = settings.CaptureSettings.ScreenRecordCamera,
                    CameraDeviceId = settings.CaptureSettings.ScreenRecordCameraDeviceId,
                    CameraResolution = settings.CaptureSettings.ScreenRecordCameraResolution,
                    CameraFramesPerSecond = settings.CaptureSettings.ScreenRecordCameraFPS,
                    CameraPosition = settings.CaptureSettings.ScreenRecordCameraPosition,
                    CameraShape = settings.CaptureSettings.ScreenRecordCameraShape,
                    CameraWidthPercent = settings.CaptureSettings.ScreenRecordCameraWidthPercent,
                    CameraMargin = settings.CaptureSettings.ScreenRecordCameraMargin,
                    RequireHardwareEncoder = settings.CaptureSettings.ScreenRecordRequireHardwareEncoder,
                    IncludeCursor = settings.CaptureSettings.ScreenRecordShowCursor,
                    HdrToneMapping = settings.CaptureSettings.ScreenRecordHDRToneMapping,
                    Duration = settings.CaptureSettings.ScreenRecordFixedDuration ? TimeSpan.FromSeconds(settings.CaptureSettings.ScreenRecordDuration) : TimeSpan.Zero
                };
                nativeRecorder = CreateNativeRecorder(options);
                try
                {
                    recordForm.ChangeState(ScreenRecordState.BeforeStart);
                    // Initialize the GPU, codecs and audio endpoints before the countdown.
                    // Prepare does not start video or audio capture.
                    await AwaitNativeStepAsync(nativeRecorder, nativeRecorder.PrepareAsync(), "prepare the capture session");

                    int delay = settings.CaptureSettings.ScreenRecordStartDelayEnabled
                        ? (int)(settings.CaptureSettings.ScreenRecordStartDelay * 1000) : 0;
                    if (delay > 0)
                    {
                        recordForm.InvokeSafe(() => recordForm.StartCountdown(delay));
                        recordForm.RecordResetEvent.WaitOne(delay);
                    }
                    recordForm.ConsumeRestartRequest();
                    if (recordForm.Status == ScreenRecordingStatus.Aborted) return true;
                    if (recordForm.Status == ScreenRecordingStatus.Stopped) return true;
                    // A waiting recording region can be dragged. Rebuild for its final physical coordinates.
                    if (captureWindow == IntPtr.Zero && options.Region != recordForm.RecordingRegion)
                    {
                        await nativeRecorder.DisposeAsync();
                        nativeRecorder = CreateNativeRecorder(options with { Region = recordForm.RecordingRegion });
                        await AwaitNativeStepAsync(nativeRecorder, nativeRecorder.PrepareAsync(), "prepare the capture session for the moved region");
                    }
                    recordForm.ChangeState(ScreenRecordState.AfterStart);
                    using (IDisposable highlighter = settings.CaptureSettings.ScreenRecordMouseHighlighter
                        ? await MouseHighlighterManager.BeginRecordingAsync(settings.ToolsSettings.MouseHighlighterOptions) : null)
                    using (IDisposable inputHints = settings.CaptureSettings.ScreenRecordShowInputOverlay && captureWindow == IntPtr.Zero
                        ? await RecordingInputOverlayManager.TryBeginRecordingAsync(recordForm.RecordingRegion,
                            settings.CaptureSettings.ScreenRecordInputOverlayOptions) : null)
                    {
                        nativeRecorder.EncodingProgressChanged += progress =>
                        {
                            if (progress == 0) highlighter?.Dispose();
                        };
                        await AwaitNativeStepAsync(nativeRecorder, nativeRecorder.StartAsync(), "start capture");
                        if (recordForm.Status == ScreenRecordingStatus.Aborted || recordForm.RestartRequested)
                            nativeRecorder.RequestAbort();
                        else if (recordForm.Status == ScreenRecordingStatus.Stopped)
                            nativeRecorder.RequestStop();
                        else ScreenRecorder_RecordingStarted();
                        var result = await AwaitNativeCompletionAsync(nativeRecorder);
                        completed = true;
                        DebugHelper.WriteLine("Native screen recording completed. Encoder: {0}, hardware: {1}, frames: {2}, dropped: {3}, audio discontinuities: {4}",
                            result.Encoder.Name, result.Encoder.IsHardwareAccelerated, result.VideoFrames, result.DroppedVideoFrames, result.AudioDiscontinuities);
                    }
                }
                catch (OperationCanceledException) when (recordForm.Status == ScreenRecordingStatus.Aborted || recordForm.Status == ScreenRecordingStatus.Stopped || recordForm.RestartRequested)
                {
                    // A stop during preparation or before the first frame removes the incomplete file.
                }
                finally
                {
                    // A capture thread stuck inside Windows Graphics Capture never signals completion, so the
                    // shutdown of a failed session must itself be bounded. Without this the whole recording
                    // path waits forever and the shortcut stops responding.
                    NativeScreenRecorder session = nativeRecorder;
                    nativeRecorder = null;
                    if (session != null)
                    {
                        try
                        {
                            await session.DisposeAsync().AsTask().WaitAsync(NativeSessionShutdownTimeout);
                        }
                        catch (TimeoutException)
                        {
                            DebugHelper.WriteLine("Native screen recording: the capture thread did not shut down within {0} seconds. The session was abandoned.", (int)NativeSessionShutdownTimeout.TotalSeconds);
                        }
                        catch (Exception e)
                        {
                            DebugHelper.WriteException(e, "Native screen recording: could not shut down the session cleanly.");
                        }
                    }
                    if (!completed)
                    {
                        // Zero frame fragments have no moov box and cannot be played, so never leave them behind.
                        FileHelpers.DeleteFile(recordingPath);
                    }
                    recordForm.ChangeState(ScreenRecordState.RecordingEnd);
                }
                if (recordForm.RestartRequested)
                {
                    FileHelpers.DeleteFile(recordingPath);
                    continue;
                }
                TaskHelpers.PlayNotificationSoundAsync(NotificationSound.ActionCompleted, settings);
                bool aborted = recordForm.Status == ScreenRecordingStatus.Aborted;
                if (aborted) FileHelpers.DeleteFile(recordingPath);
                if (!aborted && completed)
                {
                    try { File.Move(recordingPath, path, replaceExisting); }
                    catch (Exception ex)
                    {
                        throw new IOException($"The recording finished, but its output could not be moved to '{path}'. The completed recording is available at '{recordingPath}'.", ex);
                    }
                }
                return aborted || !completed;
            }
        }

        /// <summary>How long a single native capture step may take before the session is abandoned.</summary>
        private static readonly TimeSpan NativeStepTimeout = TimeSpan.FromSeconds(15);

        /// <summary>How long a failed native session may take to shut down before it is abandoned.</summary>
        private static readonly TimeSpan NativeSessionShutdownTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Native capture blocks inside Windows Graphics Capture on some virtual display adapters and never
        /// reports an error, so every step is bounded. A timed out session is aborted, its partial output is
        /// removed and the caller gets an actionable message instead of a frozen recorder.
        /// </summary>
        private static async Task AwaitNativeStepAsync(NativeScreenRecorder recorder, Task step, string stepName)
        {
            try
            {
                await step.WaitAsync(NativeStepTimeout);
            }
            catch (TimeoutException)
            {
                DebugHelper.WriteLine("Native screen recording: {0} did not finish within {1} seconds. Aborting the session.",
                    stepName, (int)NativeStepTimeout.TotalSeconds);
                recorder.RequestAbort();
                throw new TimeoutException($"Native screen recording could not {stepName} within {(int)NativeStepTimeout.TotalSeconds} seconds. " +
                    "This display may not support Windows Graphics Capture. Turn off \"Use native screen recorder\" in the capture settings to record with FFmpeg instead.");
            }
        }

        /// <summary>How long a stop request may take to turn into a finalized file before the session is abandoned.</summary>
        private static readonly TimeSpan NativeStopTimeout = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Waits for the native recording to finish. The recorder finalizes the file on its own capture thread, so a
        /// thread blocked inside Windows Graphics Capture or the media encoder never completes. Once the user asks to
        /// stop, the wait is bounded; a timed out session is aborted so the caller can clean up the window, delete the
        /// partial file and accept the next recording instead of leaving the shortcut dead.
        /// </summary>
        private static async Task<NativeRecordingResult> AwaitNativeCompletionAsync(NativeScreenRecorder recorder)
        {
            DateTime stopRequestedAt = default;

            while (true)
            {
                try
                {
                    return await recorder.Completion.WaitAsync(TimeSpan.FromMilliseconds(250));
                }
                catch (TimeoutException)
                {
                    // Still recording; check whether a stop was requested meanwhile.
                }

                bool stopping = recordForm.Status is ScreenRecordingStatus.Stopped or ScreenRecordingStatus.Aborted
                    || recordForm.RestartRequested;

                if (!stopping)
                {
                    stopRequestedAt = default;
                    continue;
                }

                if (stopRequestedAt == default)
                {
                    stopRequestedAt = DateTime.UtcNow;
                }
                else if (DateTime.UtcNow - stopRequestedAt > NativeStopTimeout)
                {
                    DebugHelper.WriteLine("Native screen recording: the recorder did not finish {0} seconds after the stop request. Abandoning the session.",
                        (int)NativeStopTimeout.TotalSeconds);
                    recorder.RequestAbort();
                    throw new TimeoutException($"The native recorder did not stop within {(int)NativeStopTimeout.TotalSeconds} seconds. " +
                        "Its capture or encoding thread is stuck, so the unfinished recording was discarded. " +
                        "Turn off \"Use native screen recorder\" in the capture settings to record with FFmpeg instead.");
                }
            }
        }

        private static NativeScreenRecorder CreateNativeRecorder(NativeRecordingOptions options)
        {
            NativeScreenRecorder recorder = new(options);
            recorder.Diagnostic += message => DebugHelper.WriteLine("Native recorder: " + message);
            recorder.EncodingProgressChanged += progress =>
            {
                if (progress == 0)
                {
                    recordForm.ChangeState(ScreenRecordState.RecordingEnd);
                    recordForm.ChangeState(ScreenRecordState.Encoding);
                }
                ScreenRecorder_EncodingProgressChanged(progress);
            };
            return recorder;
        }

        private static void ScreenRecorder_RecordingStarted()
        {
            recordForm.ChangeState(ScreenRecordState.AfterRecordingStart);
        }

        private static void ScreenRecorder_EncodingProgressChanged(int progress)
        {
            recordForm.ChangeStateProgress(progress);
        }

        private static string ProcessTwoPassEncoding(string input, TaskMetadata metadata, TaskSettings taskSettings, bool deleteInputFile = true)
        {
            string screenshotsFolder = TaskHelpers.GetScreenshotsFolder(taskSettings, metadata);
            string fileName = TaskHelpers.GetFileName(taskSettings, taskSettings.CaptureSettings.FFmpegOptions.Extension, metadata);
            string output = Path.Combine(screenshotsFolder, fileName);

            try
            {
                if (taskSettings.CaptureSettings.FFmpegOptions.VideoCodec == FFmpegVideoCodec.gif)
                {
                    screenRecorder.FFmpegEncodeAsGIF(input, output);
                }
                else
                {
                    screenRecorder.FFmpegEncodeVideo(input, output);
                }
            }
            finally
            {
                if (deleteInputFile && !input.Equals(output, StringComparison.OrdinalIgnoreCase) && File.Exists(input))
                {
                    File.Delete(input);
                }
            }

            return output;
        }
    }
}
