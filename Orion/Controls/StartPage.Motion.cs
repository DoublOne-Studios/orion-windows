using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using System;
using System.Numerics;

namespace Orion
{
    /// <summary>
    /// Start page motion: a staggered fade-and-rise when the page appears, and
    /// a small lift on hover. All of it is skipped when Windows animations are
    /// turned off (Settings → Accessibility → Visual effects).
    /// </summary>
    public sealed partial class StartPage
    {
        private static readonly TimeSpan EntranceDuration = TimeSpan.FromMilliseconds(220);
        private static readonly TimeSpan EntranceStagger = TimeSpan.FromMilliseconds(40);
        private static readonly TimeSpan HoverDuration = TimeSpan.FromMilliseconds(150);

        private static bool AnimationsEnabled
        {
            get
            {
                try { return new Windows.UI.ViewManagement.UISettings().AnimationsEnabled; }
                catch { return true; }
            }
        }

        /// <summary>Fades each section in from 8 px below, one after another.</summary>
        private void PlayEntrance()
        {
            UIElement[] sections = [GreetingText, SearchBox, FavoritesGrid, ListsGrid];
            if (!AnimationsEnabled)
            {
                foreach (UIElement section in sections)
                {
                    Visual v = ElementCompositionPreview.GetElementVisual(section);
                    v.Opacity = 1;
                }
                return;
            }

            for (int i = 0; i < sections.Length; i++)
            {
                UIElement section = sections[i];
                ElementCompositionPreview.SetIsTranslationEnabled(section, true);
                Visual visual = ElementCompositionPreview.GetElementVisual(section);
                Compositor compositor = visual.Compositor;
                TimeSpan delay = EntranceStagger * i;
                CubicBezierEasingFunction ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.2f, 1f));

                ScalarKeyFrameAnimation fade = compositor.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(0, 0);
                fade.InsertKeyFrame(1, 1, ease);
                fade.Duration = EntranceDuration;
                fade.DelayTime = delay;
                fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

                Vector3KeyFrameAnimation rise = compositor.CreateVector3KeyFrameAnimation();
                rise.InsertKeyFrame(0, new Vector3(0, 8, 0));
                rise.InsertKeyFrame(1, Vector3.Zero, ease);
                rise.Duration = EntranceDuration;
                rise.DelayTime = delay;
                rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

                visual.StartAnimation("Opacity", fade);
                visual.StartAnimation("Translation", rise);
            }
        }

        /// <summary>Favourite tiles: scale the icon well to 1.03 and brighten it on hover.</summary>
        private void AttachHoverLift(Button button, Border well, string restKey, string hoverKey)
        {
            button.PointerEntered += (_, _) =>
            {
                well.Background = ThemeBrush(hoverKey);
                AnimateScale(well, 1.03f);
            };
            button.PointerExited += (_, _) =>
            {
                well.Background = ThemeBrush(restKey);
                AnimateScale(well, 1f);
            };
            button.PointerCanceled += (_, _) =>
            {
                well.Background = ThemeBrush(restKey);
                AnimateScale(well, 1f);
            };
            button.PointerCaptureLost += (_, _) => AnimateScale(well, 1f);
            button.AddHandler(PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => AnimateScale(well, 0.97f)), true);
            button.AddHandler(PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => AnimateScale(well, 1.03f)), true);
        }

        /// <summary>List rows: a soft highlight on hover.</summary>
        private void AttachHoverHighlight(Button button, Border surface)
        {
            button.PointerEntered += (_, _) => surface.Background = ThemeBrush("StartPageRowHoverBrush");
            button.PointerExited += (_, _) => surface.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.PointerCanceled += (_, _) => surface.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }

        private static void AnimateScale(FrameworkElement element, float scale)
        {
            Visual visual = ElementCompositionPreview.GetElementVisual(element);
            visual.CenterPoint = new Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
            if (!AnimationsEnabled)
            {
                visual.Scale = new Vector3(scale, scale, 1);
                return;
            }
            Vector3KeyFrameAnimation anim = visual.Compositor.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(1, new Vector3(scale, scale, 1));
            anim.Duration = HoverDuration;
            visual.StartAnimation("Scale", anim);
        }
    }
}
