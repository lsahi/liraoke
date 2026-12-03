# Storyboard JS 制作工具

在仓库根目录执行（输出目录须已存在，输出文件须为新文件）：

```powershell
tools/ai-runtime/node.exe tools/storyboard/generate.mjs tools/storyboard/lyric-entry.mjs preview.osb
```

可在命令末尾提供 JSON 数据文件。例如 `{"cues":[{"image":"SB/watasiha.png","start":21734,"end":22202}]}`。
图片路径相对于目标谱面目录。请在独立的测试谱面副本预览，避免把生成结果与原有演出重复叠加。

设计文件导出 `default function ({ sprite }, data)`。普通 JS 的函数、循环和数学运算可用于编排场景。
`sprite(path, {layer, origin, x, y})` 创建实例，默认前景、中心原点、坐标 (320,240)。
动作采用 `(开始毫秒, 结束毫秒, 起始值, 终值, easing)`，终值默认等于起始值，缓动默认线性。
move、vectorScale 使用二维数组，colour 使用 RGB 整数数组；moveX、moveY、scale、rotate（弧度）和 fade 使用数值。
产物是常规 .osb 文本；素材单独提供。JS 仅在制作时由 Node 执行，具有当前用户权限。运行前应审阅生成的代码。
