# Snapus

> **Warning: early stage, not ready for use.** The project is being designed; there is no working build yet.

Snapus is a small screen-capture utility for Windows 10/11 (x64). Press a hotkey, select an area, mark it up in place and copy the result to the clipboard or save it as PNG.

## Planned features

- Area selection across multiple monitors with mixed DPI.
- Pixelation to hide sensitive data such as card numbers.
- Text, rectangle (outline or filled), line, arrow and freeform drawing.
- Optional coloured border around the image.
- Clipboard copy on confirmation; save to PNG remembering the last folder.
- Runs from the tray; single portable exe; small size and memory use.

Built with Rust and the Win32 API (`windows-rs`).

## License

[MIT](LICENSE)
