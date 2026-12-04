using System;
using System.Windows.Markup;

namespace ZenTimings.Localization
{
    /// <summary>
    /// XAML text from <see cref="UiText"/>: <c>Text="{loc:Text Key}"</c> with
    /// <c>xmlns:loc="clr-namespace:ZenTimings.Localization"</c>. Resolved once, when the element is created.
    /// </summary>
    [MarkupExtensionReturnType(typeof(string))]
    public sealed class TextExtension : MarkupExtension
    {
        public TextExtension(string key)
        {
            Key = key;
        }

        [ConstructorArgument("key")]
        public string Key { get; }

        public override object ProvideValue(IServiceProvider serviceProvider) => UiText.Get(Key);
    }
}
