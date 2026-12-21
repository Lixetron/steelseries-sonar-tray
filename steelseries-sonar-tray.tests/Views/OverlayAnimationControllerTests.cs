using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using SonarQuickMixer.Views;

namespace SonarQuickMixer.Tests.Views;

public class OverlayAnimationControllerTests
{
    [Fact]
    public void SetViewSlideState_CompletesPendingViewSlideAnimation()
    {
        RunOnStaThread(() =>
        {
            var controller = new OverlayAnimationController(new Window(), new Border());
            var element = new Border();
            var pending = controller.AnimateViewSlideAsync(element, 120, 220, new CubicEase());

            controller.SetViewSlideState(element, 0);

            Assert.True(pending.IsCompleted);
        });
    }

    [Fact]
    public void ClearSlideAnimations_CompletesPendingSlideAnimation()
    {
        RunOnStaThread(() =>
        {
            var window = new Window { Left = 0, Top = 0 };
            var controller = new OverlayAnimationController(window, new Border());
            var pending = controller.AnimateSlideAsync(10, 1, 240, new CubicEase());

            controller.ClearSlideAnimations();

            Assert.True(pending.IsCompleted);
        });
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (error is not null)
        {
            throw new Xunit.Sdk.XunitException(error.ToString());
        }
    }
}
