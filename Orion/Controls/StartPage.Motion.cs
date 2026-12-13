using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using System;
using System.Collections.Generic;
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
            UIElement[] sections = [SearchBox, FavoritesGrid, ListsGrid];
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

        /// <summary>
        /// List rows: a soft highlight on hover. In High Contrast the highlight
        /// is the system highlight colour, so the row's text and icons switch to
        /// the matching highlight-text colour while hovered.
        /// </summary>
        private void AttachHoverHighlight(Button button, Border surface)
        {
            // Local Foreground values before the hover (UnsetValue when the
            // brush was inherited), so Exit restores exactly what was there.
            Dictionary<FrameworkElement, (DependencyProperty Property, object Value)>? savedForegrounds = null;

            void Enter()
            {
                surface.Background = ThemeBrush("StartPageRowHoverBrush");
                if (!AccessibilityInfo.HighContrast || savedForegrounds != null
                    || Application.Current.Resources["SystemColorHighlightTextColor"] is not Windows.UI.Color highlightText)
                    return;
                var highlightBrush = new SolidColorBrush(highlightText);
                savedForegrounds = [];
                foreach (FrameworkElement element in Descendants(surface))
                {
                    DependencyProperty? property = element switch
                    {
                        TextBlock => TextBlock.ForegroundProperty,
                        IconElement => IconElement.ForegroundProperty,
                        _ => null,
                    };
                    if (property == null)
                        continue;
                    savedForegrounds[element] = (property, element.ReadLocalValue(property));
                    element.SetValue(property, highlightBrush);
                }
            }

            void Exit()
            {
                surface.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                if (savedForegrounds == null)
                    return;
                foreach ((FrameworkElement element, (DependencyProperty property, object value)) in savedForegrounds)
                {
                    if (value == DependencyProperty.UnsetValue)
                        element.ClearValue(property);
                    else
                        element.SetValue(property, value);
                }
                savedForegrounds = null;
            }

            button.PointerEntered += (_, _) => Enter();
            button.PointerExited += (_, _) => Exit();
            button.PointerCanceled += (_, _) => Exit();
        }

        private static IEnumerable<FrameworkElement> Descendants(DependencyObject root)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement element)
                    yield return element;
                // An icon's template text follows the icon's own Foreground.
                if (child is IconElement)
                    continue;
                foreach (FrameworkElement nested in Descendants(child))
                    yield return nested;
            }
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
