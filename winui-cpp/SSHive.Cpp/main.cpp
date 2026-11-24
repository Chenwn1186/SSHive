#include "pch.h"

using namespace winrt;
using namespace Microsoft::UI::Xaml;
using namespace Microsoft::UI::Xaml::Controls;

namespace
{
    struct App : ApplicationT<App>
    {
        void OnLaunched(LaunchActivatedEventArgs const&)
        {
            window = Window();
            window.Title(L"SSHive");

            auto text = TextBlock();
            text.Text(L"SSHive \u00B7 C++/WinRT");
            text.FontSize(24);
            text.HorizontalAlignment(HorizontalAlignment::Center);
            text.VerticalAlignment(VerticalAlignment::Center);

            auto grid = Grid();
            grid.Children().Append(text);
            window.Content(grid);
            window.Activate();
        }

        Window window{ nullptr };
    };
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    init_apartment(apartment_type::single_threaded);
    Application::Start([](auto&&) { make<App>(); });
    return 0;
}
