# Panopticon

Panopticon is an open-source C# simulation framework for real-time strategy scenarios. Models, maps, and rules come from selectable content sources. The runtime is built on a reimplementation of the SAGE RTS engine.

Panopticon originated from [OpenSAGE](https://github.com/OpenSAGE/OpenSAGE).

The repository includes simulation and rendering, game-data parsers, external asset importers, headless benchmarks, a visual TestHarness, and the ReplaySketch inspection tool. Development targets scalability, extensible simulation techniques, and large-scale battle experiments across Windows, macOS, and Linux.

Content sources: the Panopticon engine host (no installed game), Command & Conquer: Generals and Zero Hour, the Battle for Middle-earth titles, and Empire Earth II (models only). Most stock scenarios and tools use Generals content.

Work in progress. The engine host runs independent maps and renders glTF models without an installed game. The repository ships no game content; content from a commercial game requires a legally acquired installation. Panopticon is not affiliated with Electronic Arts.

- [Run without an installed game](docs/developer-guide.md#running-without-an-installed-game)
- [Run with installed games](docs/developer-guide.md#running-with-installed-games)
- [Roadmap](docs/roadmap/README.md)
- [Developer guide](docs/developer-guide.md)
- [Contributing](CONTRIBUTING.md)
- [License](LICENSE.md)
