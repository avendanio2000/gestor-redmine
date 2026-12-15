# Gestor Redmine

Aplicación de escritorio (C# Windows Forms, .NET 10) para seguir los tickets de Redmine y los fuentes relacionados en GitLab. Trabaja en **solo lectura** sobre Redmine y GitLab, con una única excepción: el botón del lápiz de la tarjeta del ticket abre una ventana para editar estado, prioridad, asignado, fechas, horas estimadas y % realizado (`PUT /issues/{id}.json`) y para imputar horas con los mismos campos del formulario "Tiempo dedicado" (`POST /time_entries.json`). Muestra lo que se va a enviar, pide confirmación y recién entonces escribe en Redmine; si el ticket cambió mientras tanto, no pisa nada. Las demás consultas son solo `GET`.

## Primeros pasos

**Descargar sin compilar**

En [la última versión publicada](https://github.com/avendanio2000/gestor-redmine/releases/latest) está el ZIP para Windows 10 u 11 de 64 bits, que no requiere instalar .NET ni compilar: descomprimilo entero y abrí `RedmineGestor.exe` (las instrucciones van en `LEEME.txt`). La app no está firmada, así que Windows puede avisar que no la reconoce; si el antivirus o tu organización la bloquean, consultá con Sistemas. Después seguí en **Conectar tu cuenta**.

**Qué hace falta para compilar**

- Windows 10 u 11.
- Visual Studio 2026 con la carga de trabajo ".NET desktop", o el SDK de .NET 10.
- Opcional: Microsoft Office (Word para ver por páginas; Excel y PowerPoint para convertir a páginas), voces de Windows para la lectura en voz alta y, para los resúmenes, Claude (ver abajo).

**Compilar y abrir**

Cloná o descargá el repositorio, abrí `RedmineGestor.slnx` en Visual Studio y presioná F5 (la primera vez restaura el paquete `Anthropic` desde nuget.org), o desde la carpeta del proyecto:

```powershell
dotnet run --project src\RedmineGestor
```

**Conectar tu cuenta**

La primera vez aparece **Conexiones y claves** (después está en Configuración → Conexiones y claves…). Las direcciones ya vienen cargadas con los servidores para los que se hizo la app, que **solo responden con la VPN conectada**; si usás otros, cambialas. Falta tu clave de Redmine. Cada bloque tiene su **Probar conexión**. Si una clave ya está cargada, el campo muestra puntos de adorno y la ✕ permite reemplazarla.

| Qué | Dónde se consigue |
|---|---|
| Redmine (obligatorio) | En Redmine, **Mi cuenta** → "Clave de acceso de la API" (a la derecha). La API REST tiene que estar habilitada |
| GitLab (opcional) | En GitLab, **Access tokens**: un token con el permiso `read_api` y ninguno más |
| Resúmenes (opcional) | Según la forma elegida, ver "Resumen de documentos" |

Las claves se guardan cifradas para tu usuario de Windows en `%APPDATA%\RedmineGestor\claves.dat`, fuera del proyecto. No se escriben en la configuración ni en el repositorio, y no hay que copiarlas entre PCs: cada persona carga las suyas.

## Distribución

| Zona | Qué muestra |
|---|---|
| Barra superior | Actualizar (F5), Árbol / Tablero (Ctrl+1 / Ctrl+2), alcance, agrupar, buscador (Ctrl+F, Esc o ✕ para vaciar, recientes), abrir en Redmine, configuración, **←** y **→** para ir al ticket visto antes o después (Alt+← y Alt+→) |
| Izquierda | Árbol jerárquico de mis tickets abiertos, agrupable por proyecto, estado o tipo. Los padres que no están asignados a mí se muestran punteados como contexto. Los chips indican vencidos (rojo), los que vencen en 7 días (ámbar) y los dormidos (`zz`). |
| Centro | Detalle: encabezado con botones **+ / −** para seguir o dejar de seguir y un reloj de arena que abre las **horas imputadas** (una fila por imputación, con acumulado y estado del ticket en ese momento; opcionalmente con las subtareas). Los nodos padres del árbol tienen el mismo reloj: muestra una fila por ticket con su total, la última carga, quiénes imputaron y las actividades, y con doble clic su detalle. En ambas ventanas la columna "Cargado el" es opcional y las columnas se redimensionan (doble clic en el borde para ajustar); los anchos y esa opción se recuerdan para cualquier ticket o nodo, salvo "Asunto", "Imputaron" y "Actividades", que se ajustan solas para quedar en un renglón. En la ventana de un nodo, al desplazarse de costado quedan fijas las columnas hasta "Ticket", también en el Excel exportado. **Exportar a Excel** genera un `.xlsx` con el encabezado y las filas tal como se ven (mismas columnas y orden), con total, filtro y enlaces a los tickets; no necesita Excel para crearlo. Debajo: los datos principales en tres tarjetas (estado, prioridad, asignado y autor · fechas y horas · % realizado y tiempo sin cambios), campos personalizados, descripción, subtareas, relaciones e histórico |
| Abajo | Adjuntos: abrir, guardar como y copiar a la carpeta de trabajo. Las columnas se redimensionan (doble clic en el borde para ajustar) y se recuerdan |
| Derecha | Pestañas **Vista previa** del adjunto seleccionado, **Fuentes** (archivos que cambió el ticket) y **Trabajo**: carpeta local, bloque "Desarrollo" de las notas, GitLab (rama, MR, borrador, pipeline y Sonar) y ambientes |
| Tablero | Indicadores clickeables y grilla ordenable con filtros de proyecto, estado, tipo, prioridad, vencimiento, antigüedad y dormidos |

### Alcance

El selector **Alcance** de la barra superior define qué se lista en el árbol y en el tablero:

- **Mis tickets**: asignados a mí, más los seguidos y monitoreados.
- **Agrupadores**: el árbol completo (todos los niveles) de los agrupadores configurados, de cualquier asignado. "Con cerrados" suma los tickets cerrados. Se editan en Configuración → Editar agrupadores….
- **Proyecto**: todos los tickets abiertos de un proyecto, o de todos los proyectos, como la lista de Redmine.
- **Todos**: busca con la búsqueda del propio Redmine (abiertos y cerrados). Se escribe y se aprieta Enter: un número abre ese ticket con sus subtareas; un texto busca en asunto, descripción y notas (hasta 200 resultados, los más recientes).

Al abrir, la app vuelve a como quedó al cerrarla: alcance, agrupado, texto del buscador, ramas plegadas y desplazamiento del árbol, ticket y adjunto elegidos, vista (árbol o tablero), filtros y orden del tablero y pestaña derecha. Eso se guarda en `estado.json`, junto a `config.json`. Si quedó en **Todos** sin ninguna búsqueda, abre en **Mis tickets**.

En los demás alcances el buscador filtra lo que ya está cargado; si no hay coincidencias, Enter pasa a **Todos** y busca en Redmine. Una búsqueda queda en la lista de recientes cuando después se elige un ticket en el árbol. Mientras se carga, la barra de estado muestra una barrita de avance y se puede cambiar de alcance sin esperar.

En los alcances amplios, mis tickets se destacan con la insignia MÍO y los demás muestran su asignado. El tablero suma la columna Asignado y el filtro Origen (Asignados a mí / Seguidos / Otros), y el árbol se puede agrupar por Asignado.

Desde la línea de comandos: `RedmineGestor.exe 1234` abre ese ticket y `RedmineGestor.exe --tablero` arranca en el tablero. `--agrupadores`, `--proyecto=95` (`-1` = todos), `--mios` y `--buscar=1234` eligen el alcance inicial; `--vista-previa` y `--fuentes` abren esas pestañas.

## Vista previa de adjuntos

**Páginas** (solo en documentos de Word, apagado por defecto) muestra el documento con el Word real dentro del panel: páginas, zoom y selección como en Word, y la lectura en voz alta marca la palabra en el propio documento. Usa un Word aparte que arranca la primera vez (unos segundos) sobre una copia de solo lectura, sin macros y protegida contra cambios, y se cierra con la app o al apagar el botón (el visor continuo falla si queda un Word oculto abierto). Las flechas junto al botón pasan a la página anterior o siguiente. Es una técnica que Microsoft no soporta: si Word falla, apagá el botón. Mientras Word tiene el foco, los atajos de teclado de la app no responden.

**Planillas y presentaciones.** En Excel y PowerPoint, **Páginas** (apagado por defecto, aparte del de Word) los convierte a PDF con el Office instalado y los muestra como un PDF: miniaturas, zoom, lectura y ventana grande. Tarda unos segundos la primera vez; hasta 40 páginas o diapositivas. El archivo se abre de solo lectura, sin macros ni actualización de vínculos, y no se guarda; cada hoja de Excel se ajusta al ancho de la página. Los protegidos con contraseña no se convierten. Si PowerPoint ya está abierto se usa ese mismo, sin tocar tus presentaciones.

**Ventana de lectura.** El botón **⤢** de la vista previa (documentos de Word por páginas, PDF, imágenes y planillas o presentaciones por páginas) muestra lo mismo en grande, en una ventana vertical y centrada, con zoom (− / + / Ancho o Ajustar), play, elección de voz y el mismo seguimiento de la lectura. El botón de lista abre abajo el **resumen**, el mismo panel de la vista previa (si ya estaba abierto, aparece solo). En documentos con páginas suma flechas, "Página X de Y" y, a la izquierda, las **miniaturas** (botón de la punta, activado por defecto): la actual queda marcada y un clic lleva a esa página. El divisor al costado cambia su ancho. El documento se ve en una tarjeta pareja con la de las miniaturas; en PDF, imágenes, Excel y PowerPoint el fondo entre hojas es el mismo gris (en Word ese fondo lo pinta Word). En Word, play sin selección lee desde la página que se está viendo; en PDF e imágenes lee la zona marcada o todo. Mientras está abierta, en la vista previa queda una foto atenuada (en grises) de lo que se veía, para que no compita con la ventana. Al cerrarla (✕, o Esc si el foco no está en el documento) todo vuelve en la página donde quedaste; se recuerdan el tamaño y si las miniaturas estaban a la vista. De un PDF se ven hasta 20 páginas, como en la vista previa.

**Abrir** entrega al programa una copia de solo lectura (en `%LOCALAPPDATA%\RedmineGestor\abiertos`), así nunca toma el archivo que usa la vista previa. Para modificarlo, **Guardar como** o **Copiar a carpeta de trabajo**.

Al hacer clic en una fila de la grilla, el panel derecho pasa a la pestaña Vista previa. Los PDF los dibuja la app con el motor de PDF de Windows (hasta 20 páginas).

Imágenes y archivos de texto (txt, sql, xml, json, log…) los dibuja la app; HTML y SVG se muestran como texto, nunca se ejecutan. El resto usa el visor que Windows tiene registrado (el del panel de vista previa del Explorador): Word, Excel, PowerPoint, RTF. Los visores corren fuera de la app; solo si Windows no puede arrancar su proceso anfitrión, y solo para visores propios de Windows, se cargan dentro. Los correos `.msg` tienen además un lector propio de respaldo, que no necesita Outlook. Solo se descarga el adjunto cuando la pestaña está visible.

## Lectura en voz alta

En la pestaña **Vista previa**, arriba a la derecha: **play** lee el contenido (se convierte en **stop** mientras lee) y la **ruedita** elige entre las voces SAPI5 de Windows de 64 bits. Si hay una selección se lee solo eso: texto marcado en archivos de texto, correos y Word, o una zona dibujada con el mouse sobre un PDF o una imagen (Esc la quita en PDF).

El texto de Word, Excel, PowerPoint y PDF sale de los filtros de búsqueda de Windows; las zonas marcadas, las imágenes y los PDF que son solo fotos se reconocen con el OCR de Windows, en el equipo. La lectura se corta al cambiar de adjunto.

## Resumen de documentos

El botón de lista, junto a play, abre debajo de la vista previa un panel redimensionable con un resumen del documento, en tres largos: **Compacto** (un párrafo), **Medio** y **Full**. Cómo se hace se elige en Configuración → Conexiones y claves:

| Forma | Qué necesita | Costo | ¿El texto sale de la PC? |
|---|---|---|---|
| Claude con tu plan | El comando `claude` instalado y con sesión (`claude auth login`) y una suscripción Pro, Max, Team o Enterprise | Usa el cupo del plan | Sí, a Claude |
| Claude con clave de API | Una clave de la consola de Anthropic | Pago por uso | Sí, a Claude |
| claude.ai gratis | Una cuenta en claude.ai. La app copia el documento y abre la página; vos pegás la respuesta | Gratis, manual | Sí, a tu cuenta de claude.ai |
| Básico sin IA | Nada | Gratis | No |

En **Automático** (predeterminado) se usa la primera disponible: comando `claude`, clave de API y, si no, el básico. El plan gratuito de claude.ai no permite que una aplicación lo use por su cuenta: por eso es a mano. El resumen básico solo elige frases del documento; es mucho más limitado.

**Antes de enviar un documento a Claude, confirmá que tu organización lo permita.**

- Cada resumen se guarda por adjunto y por largo (`%LOCALAPPDATA%\RedmineGestor\resumenes`): al volver al documento se muestra sin consumir cupo. Solo **↻** lo vuelve a generar.
- Al cambiar de adjunto o de largo con el panel abierto no se genera nada solo: aparece el botón **Generar resumen**.
- El pie indica el modelo y los tokens consumidos. Con el comando o la API, el modelo se elige en el panel (Haiku por defecto, el liviano).
- Documentos de más de 150.000 caracteres: se resume el comienzo y se indica.
- `claude` se lanza sin herramientas, sin servidores MCP, sin configuración local y sin guardar la conversación. Si no se lo encuentra, `ClaudeCommand` en `config.json` indica su ruta.
## Leer la descripción y las notas

Al pasar el mouse por la descripción o por el texto de una nota del histórico aparece un **play** chico arriba a la derecha; mientras lee queda como **stop**. Los cambios de propiedades (estados, adjuntos…) no se leen.

## Seguimiento de la lectura

Mientras se lee se marca el párrafo y, más fuerte, la palabra actual:

- Descripción, notas y resumen: sobre el mismo texto, desplazándose solo si hace falta.
- Adjuntos de la vista previa: en una franja debajo del documento, que se cierra al terminar (dentro del visor de Word o del PDF no se puede marcar).

## Tarjeta del título

Clic derecho sobre ella: **Fijar encabezado** la deja inmóvil arriba del panel central, y **Color de fondo del encabezado…** abre una cuadrícula de colores básicos; el texto pasa a blanco o negro según el brillo del fondo. La casilla **Aplicar también a los nodos finales del árbol** pinta con ese color las tarjetas sin hijos; el borde sigue mostrando el color del estado.

## Divisores

Se recuerda dónde dejaste los divisores: ancho del árbol, ancho del panel derecho, alto de los adjuntos y la lista de la pestaña Fuentes.

## Archivos fuentes del ticket

La pestaña **Fuentes** busca en GitLab, solo al abrirla, y combina: enlaces a merge requests y commits en las notas, la rama del bloque "Desarrollo", merge requests de cualquier repositorio que nombran el número (en un hito, también el de sus subtareas) y commits de cualquier rama cuyo mensaje lo nombra, en los repositorios ya identificados. Si nada indica el repositorio (una rama recién subida, sin merge request ni nota), lo busca por las ramas que nombran el número: primero entre tus envíos recientes y después en los proyectos donde sos miembro (hasta 15 con actividad desde que existe el ticket); los avisos dicen por qué rama se encontró. Los merge requests de pasaje entre ambientes no listan archivos porque traen cambios de otros tickets. Lo que solo comparte la rama, y los merge requests cuyo título nombra el ticket pero cuyos commits nombran otro, se muestran aparte y no se cuentan.

Clic en un archivo muestra las diferencias en color; doble clic o Enter lo abre en GitLab; **Copiar lista** copia los archivos del ticket y **Ampliar** abre las diferencias en una ventana grande. Si el número no figura en ningún lado y no hay bloque "Desarrollo", no se pueden encontrar. Los scripts de base que no se suben a GitLab no figuran.

GitLab limita las consultas por minuto. Si responde 429, la pestaña avisa, espera y reintenta sola (hasta algo más de un minuto); si aun así no responde, indica que la búsqueda quedó incompleta y no la guarda.

## Configuración

Direcciones, claves y la forma de resumir se cargan desde **Conexiones y claves**. El resto se crea solo en `%APPDATA%\RedmineGestor\config.json`:

- `RedmineUrl`, `GitLabUrl` y `SummaryMode`: lo que se elige en la pantalla de conexiones.
- `RedmineHeaderFile`: alternativa a cargar la clave en la app, un archivo con `X-Redmine-API-Key: <clave>` (por defecto `%USERPROFILE%\.redmine\header.txt`). Se usa si no hay una guardada.
- `GitLabHeaderFile`: lo mismo para GitLab, con `PRIVATE-TOKEN: <token>` (por defecto `%USERPROFILE%\.gitlab\header.txt`).
- `WorkRoot` / `WorkFolderPattern`: carpeta de trabajo por ticket (por defecto `C:\Trabajo\Redmine\RM-{id}`).
- `FollowedIssues`: tickets que sigo aunque no estén asignados a mí; se ven con sus hijos abiertos y la insignia SEGUIDO. Se agregan con "＋ Seguir…" o con clic derecho en el árbol; no se escribe nada en Redmine. Si uno además está asignado a mí, al agrupar por Origen aparece en los dos nodos.
- `IncludeWatched`: sumar los tickets abiertos que monitoreo en Redmine (insignia MONITOREO).
- `RecentSearches`: búsquedas recientes del buscador (también se borran desde Configuración).
- `Appearance`: "Claro" (predeterminado) u "Oscuro". Se cambia desde Configuración → Apariencia; la app se reinicia y vuelve al mismo ticket.
- `HeaderPinned`, `HeaderColor` y `Voice`: encabezado fijado, su color ("#RRGGBB", vacío = predeterminado) y la voz de lectura.
- `ColorTreeLeaves`: usar ese color también en las tarjetas finales del árbol (activado, con verde `#377D22`, en una instalación nueva).
- `LeftPanelWidth`, `RightPanelWidth`, `AttachmentsHeight` y `SourcesListRatio`: posición de los divisores (0 = predeterminada).
- `DormantDays`: días sin cambios para considerar un ticket dormido (30).
- `ListValues`: equivalencias de los campos de lista que la API devuelve como número (el catálogo `/custom_fields.json` exige ser administrador).
- `Environments`: ambientes que se muestran (DEV, TEST, PROD).

Las claves nunca se guardan en `config.json` ni en el repo. Los adjuntos se descargan por `https` con la URL armada desde la base configurada, porque Redmine devuelve `content_url` con `http://`.

## Pendiente de definir

- **Ambientes**: hoy se infieren del estado del ticket y de los campos "Nro. Pasaje …" y "Tipo de pasaje …" de Redmine, si existen y, con token, de los environments de GitLab. Falta la fuente oficial.
- **Campos de tipo usuario** (Responsable, Líder…): se traducen con los miembros del proyecto; si el usuario no es miembro visible, se muestra el número.

## Compilar

```powershell
dotnet build RedmineGestor.slnx
```

### Publicar una versión

Al subir a GitHub una etiqueta `vX.Y.Z`, [GitHub Actions](.github/workflows/release.yml) compila la app, arma el ZIP para descargar y crea la release, con los mensajes de los commits desde la versión anterior como lista de cambios:

```powershell
git tag -a v0.4.0 -m "Gestor Redmine 0.4.0"
```

```powershell
git push --follow-tags
```

El ZIP se arma con `distribucion\empaquetar.ps1`, que también se puede correr a mano con `pwsh distribucion\empaquetar.ps1 -Version 0.4.0` (deja el resultado en `artefactos\`).

## Sobre este proyecto

Es una herramienta personal, compartida tal como está. No tiene relación oficial con Redmine, GitLab, Microsoft ni Anthropic. Trae como valor por defecto las direcciones de los servidores para los que se hizo (se pueden cambiar). No trae claves ni datos personales: cada persona carga los suyos.

Se distribuye con licencia MIT (ver [LICENSE](LICENSE)): podés usarla y modificarla conservando el aviso, sin garantías.

Algunas partes siguen convenciones que quizás tu Redmine no use (el bloque "Desarrollo" en las notas y los campos de pasaje); si no están, esos datos simplemente no aparecen.
