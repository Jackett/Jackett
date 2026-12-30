# Categories (Caps) Schema

```txt
Cardigann#/definitions/Caps/properties/categories
```

Simple mapping of tracker category ID to Newznab category. Use either this or categorymappings.

| Abstract            | Extensible | Status         | Identifiable            | Custom Properties | Additional Properties | Access Restrictions | Defined In                                                                            |
| :------------------ | :--------- | :------------- | :---------------------- | :---------------- | :-------------------- | :------------------ | :------------------------------------------------------------------------------------ |
| Can be instantiated | No         | Unknown status | Unknown identifiability | Forbidden         | Forbidden             | none                | [schema.json\*](../src/Jackett.Common/Definitions/schema.json "open original schema") |

## categories Type

`object` ([Categories (Caps)](schema-definitions-caps-properties-categories-caps.md))

# categories Properties

| Property | Type     | Required | Nullable       | Defined by                                                                                                                                                                                           |
| :------- | :------- | :------- | :------------- | :--------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `^.*$`   | `string` | Optional | cannot be null | [Cardigann indexer definition](schema-definitions-caps-properties-categories-caps-patternproperties-indexercategories.md "Cardigann#/definitions/Caps/properties/categories/patternProperties/^.*$") |

## Pattern: `^.*$`

Predefined Newznab/Torznab category name. See the Jackett-Categories wiki page.

`^.*$`

* is optional

* Type: `string` ([IndexerCategories](schema-definitions-caps-properties-categories-caps-patternproperties-indexercategories.md))

* cannot be null

* defined in: [Cardigann indexer definition](schema-definitions-caps-properties-categories-caps-patternproperties-indexercategories.md "Cardigann#/definitions/Caps/properties/categories/patternProperties/^.*$")

### ^.\*$ Type

`string` ([IndexerCategories](schema-definitions-caps-properties-categories-caps-patternproperties-indexercategories.md))

### ^.\*$ Constraints

**enum**: the value of this property must be equal to one of the following values:

| Value                    | Explanation |    |    |
| :----------------------- | :---------- | :- | :- |
| `"Console"`              |             |
| `"Console/NDS"`          |             |
| `"Console/PSP"`          |             |
| `"Console/Wii"`          |             |
| `"Console/XBox"`         |             |
| `"Console/XBox 360"`     |             |
| `"Console/Wiiware"`      |             |
| `"Console/XBox 360 DLC"` |             |
| `"Console/PS3"`          |             |
| `"Console/Other"`        |             |
| `"Console/3DS"`          |             |
| `"Console/PS Vita"`      |             |
| `"Console/WiiU"`         |             |
| `"Console/XBox One"`     |             |
| `"Console/PS4"`          |             |
| `"Movies"`               |             |
| `"Movies/Foreign"`       |             |
| `"Movies/Other"`         |             |
| `"Movies/SD"`            |             |
| `"Movies/HD"`            |             |
| `"Movies/UHD"`           |             |
| `"Movies/BluRay"`        |             |
| `"Movies/3D"`            |             |
| `"Movies/DVD"`           |             |
| `"Movies/WEB-DL"`        |             |
| `"Audio"`                |             |
| `"Audio/MP3"`            |             |
| `"Audio/Video"`          |             |
| `"Audio/Audiobook"`      |             |
| `"Audio/Lossless"`       |             |
| `"Audio/Other"`          |             |
| `"Audio/Foreign"`        |             |
| `"PC"`                   |             |
| `"PC/0day"`              |             |
| `"PC/ISO"`               |             |
| `"PC/Mac"`               |             |
| `"PC/Mobile-Other"`      |             |
| `"PC/Games"`             |             |
| `"PC/Mobile-iOS"`        |             |
| `"PC/Mobile-Android"`    |             |
| `"TV"`                   |             |
| `"TV/WEB-DL"`            |             |
| `"TV/Foreign"`           |             |
| `"TV/SD"`                |             |
| `"TV/HD"`                |             |
| `"TV/UHD"`               |             |
| `"TV/Other"`             |             |
| `"TV/Sport"`             |             |
| `"TV/Anime"`             |             |
| `"TV/Documentary"`       |             |
| `"XXX"`                  |             |
| `"XXX/DVD"`              |             |
| `"XXX/WMV"`              |             |
| `"XXX/XviD"`             |             |
| `"XXX/x264"`             |             |
| `"XXX/UHD"`              |             |
| `"XXX/Pack"`             |             |
| `"XXX/ImageSet"`         |             |
| `"XXX/Other"`            |             |
| `"XXX/SD"`               |             |
| `"XXX/WEB-DL"`           |             |
| `"Books"`                |             |
| `"Books/Mags"`           |             |
| `"Books/EBook"`          |             |
| `"Books/Comics"`         |             |
| `"Books/Technical"`      |             |
| `"Books/Other"`          |             |
| `"Books/Foreign"`        |             |
| `"Other"`                |             |
| `"Other/Misc"`           |             |
| `"Other/Hashed"`         |             |
