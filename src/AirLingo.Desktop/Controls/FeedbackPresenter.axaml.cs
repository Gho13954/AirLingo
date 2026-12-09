using AirLingo.Desktop.ViewModels;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;

namespace AirLingo.Desktop.Controls
{
    public sealed partial class FeedbackPresenter : UserControl
    {
        private CancellationTokenSource? _toast;
        private TaskCompletionSource<bool>? _confirmation;
        private IInputElement? _previousFocus;
        public bool IsDialogOpen => DialogOverlay.IsVisible;
        public bool IsConfirmationOpen => _confirmation != null;
        public event Action<bool>? DialogVisibilityChanged;

        public FeedbackPresenter() => InitializeComponent();

        public void Show(FeedbackRequest request)
        {
            if (request.IsToast) { ShowToast(request); return; }
            _confirmation?.TrySetResult(false);
            _confirmation = null;
            CloseToast();
            if (!IsDialogOpen) _previousFocus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
            bool hasBody = request.IsError || request.Action == FeedbackOperation.Delete || request.Message.Length > 36;
            DialogTitle.Text = request.IsError ? "操作未完成" : request.Action == FeedbackOperation.Delete ? "删除成功" : hasBody ? "操作完成" : request.Message;
            DialogMessage.Text = hasBody ? request.Message : "";
            DialogBody.IsVisible = hasBody;
            DialogCancel.IsVisible = false;
            DialogConfirm.Content = "确定";
            DialogConfirm.Classes.Set("primary", true);
            DialogConfirm.Classes.Set("confirmDelete", false);
            SetIcon(DialogBadge, DialogIcon, request);
            DialogOverlay.IsVisible = true;
            DialogVisibilityChanged?.Invoke(true);
            DialogConfirm.Focus();
        }

        public Task<bool> ConfirmDeleteAsync(int count)
        {
            Show(new($"确定删除选中的 {count} 条翻译记录吗？", FeedbackKind.Success, false, FeedbackOperation.Delete));
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _confirmation = pending;
            DialogTitle.Text = "删除记录";
            DialogCancel.IsVisible = true;
            DialogConfirm.Content = "删除";
            DialogConfirm.Classes.Set("primary", false);
            DialogConfirm.Classes.Set("confirmDelete", true);
            DialogCancel.Focus();
            return pending.Task;
        }

        private static void SetIcon(Border badge, ActionIcon icon, FeedbackRequest request)
        {
            bool danger = request.IsError || request.Action == FeedbackOperation.Delete;
            badge.Classes.Set("danger", danger);
            icon.Classes.Set("danger", danger);
            badge.Classes.Set("notice", request.Kind == FeedbackKind.Notice);
            icon.Classes.Set("notice", request.Kind == FeedbackKind.Notice);
            icon.Kind = request.IsError ? "Alert" : request.Kind == FeedbackKind.Notice ? "Info" : request.Action switch
            {
                FeedbackOperation.Delete => "Delete",
                FeedbackOperation.Save => "Save",
                _ => "Check"
            };
        }

        private async void ShowToast(FeedbackRequest request)
        {
            _toast?.Cancel();
            var pending = new CancellationTokenSource();
            _toast = pending;
            ToastMessage.Text = request.Message;
            ToastCard.Classes.Set("notice", request.Kind == FeedbackKind.Notice);
            ToastMessage.Classes.Set("notice", request.Kind == FeedbackKind.Notice);
            SetIcon(ToastBadge, ToastIcon, request);
            ToastCard.IsVisible = true;
            try
            {
                await AnimateToastAsync(ToastCard, true, pending.Token);
                await Task.Delay(request.IsError ? 2500 : 1500, pending.Token);
                await AnimateToastAsync(ToastCard, false, pending.Token);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (ReferenceEquals(_toast, pending)) { _toast = null; ToastCard.IsVisible = false; }
                pending.Dispose();
            }
        }

        private static Task AnimateToastAsync(Control control, bool entering, CancellationToken token)
        {
            var transform = (TranslateTransform)(control.RenderTransform ??= new TranslateTransform());
            // Keep the final values underneath the animation so removing it cannot flash the toast back.
            control.Opacity = entering ? 1 : 0;
            transform.X = entering ? 0 : 16;
            return new Animation
            {
                Duration = TimeSpan.FromMilliseconds(entering ? 220 : 180),
                Easing = new CubicEaseOut(),
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, entering ? 0d : 1d), new Setter(TranslateTransform.XProperty, entering ? 450d : 0d) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, entering ? 1d : 0d), new Setter(TranslateTransform.XProperty, entering ? 0d : 16d) } }
                }
            }.RunAsync(control, token);
        }

        public void CloseToast()
        {
            _toast?.Cancel();
            _toast = null;
            ToastCard.IsVisible = false;
        }

        public void CloseDialog()
        {
            var pending = _confirmation;
            _confirmation = null;
            pending?.TrySetResult(false);
            if (!IsDialogOpen) return;
            DialogOverlay.IsVisible = false;
            DialogVisibilityChanged?.Invoke(false);
            _previousFocus?.Focus();
            _previousFocus = null;
        }

        private void DismissDialog(object? sender, RoutedEventArgs e)
        {
            var pending = _confirmation;
            _confirmation = null;
            CloseDialog();
            pending?.TrySetResult(true);
        }
        private void CancelDialog(object? sender, RoutedEventArgs e) => CloseDialog();
        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            CloseToast(); CloseDialog(); _previousFocus = null; base.OnDetachedFromVisualTree(e);
        }
    }
}
