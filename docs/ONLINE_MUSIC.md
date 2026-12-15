# 在线曲库与下载条件

映和在应用内完成搜索、试听、下载管理和来源查看。首次下载到本机时选择保存目录。单曲、整张专辑、翻唱、改编和封面可能涉及不同权利。请逐首核对来源和许可。

## 曲库范围

[音乐坞 RuiC-MusicDock 固定版本的音源注册表](https://github.com/HRuiCcc/RuiC-MusicDock/tree/c993ebc9f96d41f7ea6086946c2fd70e64575bc4/musicdock/sources)中，默认启用网易云音乐、酷我音乐、5sing、Audius、ccMixter、维基共享、Jamendo 和自由音乐档案。映和沿用该顺序，另保留三个补充曲库。可在顶部菜单切换「默认音源 · 8」「全部音源 · 11」或单个音源。下表列出实际实现范围和应用判断下载是否可用的技术依据。

| 曲库 | 范围 | 下载依据 |
| --- | --- | --- |
| [网易云音乐](https://music.163.com/) | 公开歌曲，MP3 播放，按歌曲标识临时解析 | 核对可播状态、播放及下载码率、歌名、艺人和时长。仅下载当前条目允许的完整音频，拒绝试听片段，检查大小与 MD5 |
| [酷我音乐](https://www.kuwo.cn/) | 公开网页标准 MP3 | 核对曲目标识、格式、标准音质的播放与下载标记。排除加密和片段。下载时复查原检索结果，核对文件长度与解码时长 |
| [5sing](https://5sing.kugou.com/) | 原创、翻唱和伴奏分别识别，优先采用可校验的较高音质 | 搜索结果带下载链接仍须核对作品页的作者设置和上传者编号。保存前再查一次，校验曲目、类型、字节数和 MD5。列表未提供时长的曲目需通过解码和最短时长检查 |
| [维基共享](https://commons.wikimedia.org/wiki/Commons:Reusing_content_outside_Wikimedia) | 音频文件，必要时通过 Openverse 找到条目编号 | 回查共享资源元数据、许可或公有领域标记、署名、限制、大小和 SHA-1 |
| [Audius](https://docs.audius.co/api/) | 可公开播放的录音 | 只为[创作者开放的下载](https://help.audius.co/product/editing-your-release)请求原文件。曲目声明允许下载、无需条件、访问许可、文件标识和文件格式需同时匹配。试听与原文件可有不同格式 |
| [ccMixter](https://ccmixter.org/) | 来源明确的混音与原创作品 | 仅选上传条目的首个主文件，确认公开下载地址、作品许可、大小和 SHA-1，避免将单独分轨当成整首 |
| [Jamendo](https://www.jamendo.com/) | Openverse 收录的 Jamendo 开放许可录音 | 核对作品编号、作者、CC 说明、索引详情和专用下载附件。索引更新可能滞后，详见下文 |
| [自由音乐档案](https://archive.org/details/freemusicarchive) | 互联网档案馆的 Free Music Archive 专区，未覆盖 [FMA 全站](https://freemusicarchive.org/app-developers) | 条目必须属于该集合，使用有许可和 MD5 的原始上传文件 |
| [互联网档案馆](https://archivesupport.zendesk.com/hc/en-us/articles/360014759692-Rights) | 补充曲库，独立筛选带许可的 FLAC | 条目和文件均通过访问限制检查，校验大小、MD5、实际格式和音轨 |
| [Incompetech](https://incompetech.com/agent-section/) | 补充曲库，Kevin MacLeod 公开目录 | 核对 ISRC、目录中的 MP3、时长和作者的 CC BY 4.0 声明 |
| [Scott Buckley](https://www.scottbuckley.com.au/library/using-this-music/) | 补充曲库，作者发布的配乐 | 作品的 CC BY 4.0 标记、明确下载的 MP3 以及同站附件的大小与时长需匹配 |

歌曲可用性会受地区、账号要求、版本和上传者设置影响。映和没有平台合作或全曲库再分发授权，未配置会员账号、代理镜像或解密服务。上游 MIT 许可仅适用于代码。平台返回的音频与下载标记不能独立证明具体用途已获许可。请核对[网易云音乐服务条款](https://music.163.com/html/web2/service.html)、[酷我音乐服务协议](https://2496.kuwo.cn/regterm.html)、[5sing 用户协议](https://5sing.kugou.com/topic/help/permission.html)及作品的实际权利状态。

## 下载与校验

- 应用内「来源与许可」显示标题、提供者、署名、许可和可用的作品地址。按「复制来源与署名」仅向系统剪贴板写入这些公开信息。试听与封面仅用会话内存。曲库只返回部分匹配项目，受限、缺少必要信息或格式不支持的记录会被过滤。
- [Openverse 的 Jamendo 导入器](https://github.com/WordPress/openverse/blob/3bfeb014b8f86294226c2b51b673919ad463aa82/catalog/dags/providers/provider_api_scripts/jamendo.py)会清理禁用下载的记录。Openverse 公开响应通常没有 [Jamendo 的逐曲下载开关](https://developer.jamendo.com/v3.0/tracks)。遇到明确禁用或异常标记，映和只保留试听。保存时重新读取索引详情，要求专用下载路径返回完整附件。该路径不会把试听流写入文件，索引复查仍不能证明作者此刻的开关状态。
- 开始保存前按上表复查来源和可用条件。来源提供摘要时比对原值，其他曲目需有明确的响应长度和已知时长。网络头、文件签名、传输长度、libmpv 音轨探测与时长检查通过后才以不可覆盖的文件名发布。初次探测缺少音轨或时长参数时，最多再用一个独立解码会话读取同一临时文件。检查仍不完整时丢弃临时文件。按音源实际提供的文件保存，不补写标签，不将有损音频转为无损。
- 保存的来源记录对应下载当时的信息。资料库备份只包含记录，原文件需单独备份。重新扫描未变化的文件会保留来源，替换文件后清除旧署名。导入旧资料不会授权新的下载目录。
- 本功能主要整合开源项目实现。具体代码和许可见[第三方声明](../THIRD_PARTY_NOTICES.md)，音乐版权归相应权利人。下载权限不包含任意再分发、改编或商业使用许可。请求主机与触发条件见[联网行为](NETWORK.md)。
