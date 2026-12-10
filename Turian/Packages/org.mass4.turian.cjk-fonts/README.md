# Studio CJK Fonts

This built-in font-pack brick provides Japanese and Simplified Chinese fallback faces for Studio. The files are
subsets of Noto Sans CJK Regular, with distinct regional forms and family names. The source font's copyright is
© 2014-2021 Adobe; its reserved font name is `Source`. Both subsets use new family names and are licensed under the SIL
Open Font License 1.1; see `LICENSE_OFL.txt`.

The source font is Noto Sans CJK 2.004. The Japanese face is subset from `NotoSansCJKjp-Regular.otf` at Noto CJK commit
`f8d157532fbfaeda587e826d4cd5b21a49186f7c` (SHA-256
`68a3fc98800b2a27b371f2fb79991daf3633bd89309d4ffaa6946fd587f375b5`). The Simplified Chinese face is subset from the
`Noto Sans CJK SC` face in `NotoSansCJK-Regular.ttc` (SHA-256
`b76b0433203017ca80401b2ee0dd69350349871c4b19d504c34dbdd80541690a`).

## Provisioning

In a source checkout, Studio resolves built-in bricks from `<checkout>/Turian/Packages`, so this brick is available at
`<checkout>/Turian/Packages/org.mass4.turian.cjk-fonts`. No separate font installation is needed. For a published Studio
or CLI, the publish target copies built-in bricks to `packages/` beside the engine assemblies in `lib/`; the expected
path is `<install>/lib/packages/org.mass4.turian.cjk-fonts`. Keep the package in that published payload when packaging
or distributing Studio. Studio selects the Japanese face first for `ja` and the Simplified Chinese face first for
`zh-Hans`, then uses the other face for characters missing from the selected regional subset.
