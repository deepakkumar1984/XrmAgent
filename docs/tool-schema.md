# Tool argument and result boundary

The static registry generates schemas for explicitly approved tool methods and validates them through `ToolDescriptor`. `ToolArgumentValidator` applies the same dialect to each call. Discovery currently accepts only required scalar `string`, `bool`, `int`, `long`, `decimal`, and `double` parameters (including nullable forms), plus an injected `CancellationToken`. Other signatures fail startup. The registry and binding rules are described in [the phase 4–5 guide](conversation-and-registry.md).

The supported dialect is deliberately small:

- The root is a non-null object. Every object schema must explicitly set `additionalProperties` to `false`; `properties` and a unique `required` list may be supplied. Unknown argument properties are rejected.
- Every node declares `type`: `object`, `array`, `string`, `boolean`, `integer`, `number`, `null`, or a two-member union containing one supported non-null type and `null`. Arrays must declare one `items` schema.
- Supported constraints are primitive `enum`, `minimum`, `maximum`, `minLength`, `maxLength`, `minItems` and `maxItems`, when applicable to that type. `title` and `description` are string annotations. Enums are limited to 256 distinct primitive values.
- `$ref`, `$defs`, `anyOf`, `oneOf`, `allOf`, `format`, `pattern`, schema-valued additional properties, and every other unsupported keyword fail descriptor validation. The implementation does not claim general JSON Schema support.
- Duplicate JSON names are rejected recursively in schemas and arguments, including escaped names that decode to the same string. Maximum nesting is 32. String lengths count Unicode scalar values. Numeric comparison is exact; a number is limited to 512 significand digits and an explicit exponent between -1000 and 1000.

Example:

```json
{
  "type": "object",
  "additionalProperties": false,
  "properties": {
    "name": { "type": ["string", "null"], "maxLength": 100 },
    "pageSize": { "type": "integer", "minimum": 1, "maximum": 100 }
  },
  "required": ["pageSize"]
}
```

`IAssistantTool.InvokeRawAsync` and `IToolExecutionPipeline.ExecuteRawAsync` bound raw UTF-8 input before parsing, reject malformed JSON, and consume call budget even for rejected attempts. Already parsed arguments follow the same schema, duplicate-name and budget checks. The future provider adapter must use the overload with its stable provider call ID for raw arguments so correlation survives interruption; no concrete provider runtime exists yet.

Canonicalization sorts object names ordinally and preserves array order. It preserves numeric lexemes and Unicode code points: `1`, `1.0` and `1e0`, or differently normalized Unicode text, may hash differently even when they look equivalent. Do not use this representation as proof of semantic equivalence for write idempotency; phase 9 must define the exact business-level operation identity. Both raw and canonicalized argument bytes must fit the configured limit.

`MaxToolResultBytes` applies to the entire public JSON result envelope using the same camelCase and string-enum settings as HTTP responses. The minimum valid configured limit is 256 bytes. Intermediate serialization is bounded; duplicate object names and nesting deeper than 32 cause result data to be omitted. Oversized results lose data first, then an oversized continuation token if necessary; `isTruncated` is set and any approval ID is preserved. Continuation tokens are capped at 1024 UTF-8 bytes. Unknown error codes are replaced with `tool_execution_failed`; only the fixed safe host codes are returned. Property-name redaction is defense in depth and does not remove secrets embedded in arbitrary text. Plugin DTOs and continuation tokens must themselves be safe to disclose.
